using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Lapsus.Settings;

// Secrets in the user's login keychain, as generic passwords under the app's bundle id. macOS ties each item to
// the Developer ID signature, so an update reads it without asking; an ad-hoc build would ask after each update.
[SupportedOSPlatform("macos")]
internal static class MacKeychain
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Service = "com.lapsus.app";
    private const int ErrSecItemNotFound = -25300;
    private const uint Utf8 = 0x0800_0100;

    private static readonly IntPtr SecClass, SecClassGenericPassword, SecAttrService, SecAttrAccount, SecValueData,
        SecReturnData, SecMatchLimit, SecMatchLimitOne, BooleanTrue, KeyCallBacks, ValueCallBacks;

    static MacKeychain()
    {
        var security = NativeLibrary.Load(SecurityFramework);
        SecClass = Constant(security, "kSecClass");
        SecClassGenericPassword = Constant(security, "kSecClassGenericPassword");
        SecAttrService = Constant(security, "kSecAttrService");
        SecAttrAccount = Constant(security, "kSecAttrAccount");
        SecValueData = Constant(security, "kSecValueData");
        SecReturnData = Constant(security, "kSecReturnData");
        SecMatchLimit = Constant(security, "kSecMatchLimit");
        SecMatchLimitOne = Constant(security, "kSecMatchLimitOne");

        var coreFoundation = NativeLibrary.Load(CoreFoundation);
        BooleanTrue = Constant(coreFoundation, "kCFBooleanTrue");
        // The callback tables are structs: CFDictionaryCreate wants their addresses, not their contents.
        KeyCallBacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks");
        ValueCallBacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks");
    }

    // Null when there is no such item or the keychain will not open (locked, no session).
    public static string? Get(string account)
    {
        var owned = new List<IntPtr>();
        try
        {
            var query = Query(account, owned, (SecReturnData, BooleanTrue), (SecMatchLimit, SecMatchLimitOne));
            if (SecItemCopyMatching(query, out var data) != 0 || data == IntPtr.Zero)
                return null;

            owned.Add(data);
            var bytes = new byte[CFDataGetLength(data)];
            Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            owned.ForEach(CFRelease);
        }
    }

    // False when the keychain refused; the caller keeps its own copy then.
    public static bool Set(string account, string value)
    {
        var owned = new List<IntPtr>();
        try
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var data = Own(owned, CFDataCreate(IntPtr.Zero, bytes, bytes.Length));
            var status = SecItemUpdate(Query(account, owned), Dictionary(owned, (SecValueData, data)));
            if (status == ErrSecItemNotFound)
                status = SecItemAdd(Query(account, owned, (SecValueData, data)), IntPtr.Zero);
            return status == 0;
        }
        finally
        {
            owned.ForEach(CFRelease);
        }
    }

    public static bool Delete(string account)
    {
        var owned = new List<IntPtr>();
        try
        {
            return SecItemDelete(Query(account, owned)) is 0 or ErrSecItemNotFound;
        }
        finally
        {
            owned.ForEach(CFRelease);
        }
    }

    private static IntPtr Query(string account, List<IntPtr> owned, params (IntPtr Key, IntPtr Value)[] more)
    {
        var service = Own(owned, CFStringCreateWithCString(IntPtr.Zero, Service, Utf8));
        var name = Own(owned, CFStringCreateWithCString(IntPtr.Zero, account, Utf8));
        return Dictionary(owned, [(SecClass, SecClassGenericPassword), (SecAttrService, service),
            (SecAttrAccount, name), .. more]);
    }

    private static IntPtr Dictionary(List<IntPtr> owned, params (IntPtr Key, IntPtr Value)[] pairs)
    {
        var keys = new IntPtr[pairs.Length];
        var values = new IntPtr[pairs.Length];
        for (var i = 0; i < pairs.Length; i++)
            (keys[i], values[i]) = pairs[i];
        return Own(owned, CFDictionaryCreate(IntPtr.Zero, keys, values, pairs.Length, KeyCallBacks, ValueCallBacks));
    }

    private static IntPtr Own(List<IntPtr> owned, IntPtr cf)
    {
        if (cf == IntPtr.Zero)
            throw new InvalidOperationException("CoreFoundation could not allocate.");
        owned.Add(cf);
        return cf;
    }

    private static IntPtr Constant(IntPtr library, string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));

    [DllImport(SecurityFramework)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemAdd(IntPtr attributes, IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [DllImport(SecurityFramework)]
    private static extern int SecItemDelete(IntPtr query);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

    [DllImport(CoreFoundation)]
    private static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFDictionaryCreate(
        IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr cf);
}
