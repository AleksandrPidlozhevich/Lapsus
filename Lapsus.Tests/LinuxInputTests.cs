using Lapsus.Core.Layout;
using Lapsus.Input;
using Lapsus.Licensing;

namespace Lapsus.Tests;

public class LinuxInputTests
{
    [Theory]
    [InlineData(30, 'A')]
    [InlineData(50, 'M')]
    [InlineData(11, '0')]
    [InlineData(59, 0x70)]
    [InlineData(88, 0x7B)]
    [InlineData(119, 0x13)]
    [InlineData(125, 0x5B)]
    [InlineData(LinuxKeys.Unknown, 0)]
    public void Kernel_key_codes_become_virtual_keys(int code, int virtualKey) =>
        Assert.Equal(virtualKey, LinuxKeys.ToVirtualKey(code));

    [Theory]
    [InlineData("us", Script.Latin, "en")]
    [InlineData("xkb:us:dvorak:eng", Script.Latin, "en")]
    [InlineData("ua", Script.Cyrillic, "uk")]
    [InlineData("us+rus", Script.Cyrillic, null)]
    [InlineData("de", Script.Latin, null)]
    public void Xkb_layouts_have_a_language(string id, Script script, string? language) =>
        Assert.Equal(language, LayoutLanguageResolver.FromXkbLayout(id, script));

    [Fact]
    public void A_domain_a_sign_in_broker_or_landscape_means_a_managed_computer()
    {
        var brokers = Directory.CreateTempSubdirectory("lapsus-brokers-");
        try
        {
            Assert.False(ManagedDeviceProbe.LinuxIsManaged(null, brokers.FullName, "inactive\n"));
            Assert.False(ManagedDeviceProbe.LinuxIsManaged("\n", brokers.FullName + "-none", null));
            Assert.True(ManagedDeviceProbe.LinuxIsManaged("corp.example\n  configured: kerberos-member", "/none", null));
            Assert.True(ManagedDeviceProbe.LinuxIsManaged("", "/none", "active\n"));

            File.WriteAllText(Path.Combine(brokers.FullName, "msentraid.conf"), "");
            Assert.True(ManagedDeviceProbe.LinuxIsManaged("", brokers.FullName, null));
        }
        finally
        {
            brokers.Delete(true);
        }
    }
}
