using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Core.Models;
using Lapsus.Localization;
using Lapsus.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed partial class ServerConnectionViewModel : ObservableObject
{
    private static readonly HttpClient Http =
        ServerHttp.Create(TimeSpan.FromSeconds(10), connectTimeout: TimeSpan.FromSeconds(5));

    // Address, key and model reach the engines at once (they read ServerConnection live); only the file waits.
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(700);

    private const int ListedModels = 5;

    private const string ModelsPath = "/models";

    private readonly ServerConnection _connection;
    private readonly Action _save;
    private readonly Action? _sourceChanged;
    private readonly string _path;
    private readonly Func<ServerTarget, Task<ServerException?>>? _probe;
    private readonly string _keyAccount;
    private readonly DispatcherTimer _saveLater;
    private bool _keyChanged;

    // Path: named in the message when the server lacks it. SourceChanged: for an engine rebuilt to switch.
    public ServerConnectionViewModel(
        ServerConnection connection, Action save, string keyAccount, string path,
        Func<ServerTarget, Task<ServerException?>>? probe = null, Action? sourceChanged = null)
    {
        _connection = connection;
        _save = save;
        _keyAccount = keyAccount;
        _path = path;
        _probe = probe;
        _sourceChanged = sourceChanged;
        _useServer = connection.UseServer;
        _url = connection.Url;
        _model = connection.Model;
        _apiKey = SettingsStore.UnsealKey(connection.Key);
        _saveLater = new DispatcherTimer { Interval = SaveDelay };
        _saveLater.Tick += (_, _) => SaveNow();
    }

    private static Localizer L => Localizer.Instance;

    [ObservableProperty] private bool _useServer;

    [ObservableProperty] private string _url;

    [ObservableProperty] private string _model;

    [ObservableProperty] private string _apiKey;

    [ObservableProperty] private string _status = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _checking;

    [RelayCommand]
    private void UseSource(string source)
    {
        UseServer = source == "Server";
    }

    partial void OnUseServerChanged(bool value)
    {
        _connection.UseServer = value;
        SaveNow();
        _sourceChanged?.Invoke();
    }

    partial void OnUrlChanged(string value)
    {
        _connection.Url = value.Trim();
        SaveLater();
    }

    partial void OnModelChanged(string value)
    {
        _connection.Model = value.Trim();
        SaveLater();
    }

    partial void OnApiKeyChanged(string value)
    {
        // Sealed with the save, not per keystroke: on a Mac each seal is a keychain write.
        _keyChanged = true;
        SaveLater();
    }

    private void SaveNow()
    {
        _saveLater.Stop();
        if (_keyChanged)
        {
            _keyChanged = false;
            _connection.Key = SettingsStore.SealKey(ApiKey.Trim(), _keyAccount);
        }
        _save();
    }

    private void SaveLater()
    {
        Status = string.Empty;
        _saveLater.Stop();
        _saveLater.Start();
    }

    private bool CanCheck() => !Checking;

    // The model list first (vLLM and Speaches have one; whisper.cpp does not), then the engine's own request.
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        switch (ServerEndpoint.TryParse(Url, out var root))
        {
            case ServerEndpointError.Empty:
            case ServerEndpointError.Invalid:
                Status = L["Server_UrlInvalid"];
                return;
            case ServerEndpointError.NeedsHttps:
                Status = L["Server_UrlNeedsHttps"];
                return;
        }

        Checking = true;
        Status = L["Server_Checking"];
        var server = new ServerTarget(root!, Model.Trim(), ApiKey.Trim());
        try
        {
            var ids = await ListModelsAsync(server);
            if (ids is { Count: > 0 } && server.Model.Length == 0)
            {
                Model = ids[0];
                server = server with { Model = ids[0] };
            }

            if (ids is { Count: > 0 } && !ids.Contains(server.Model))
            {
                Status = L.Format("Server_ModelMissing", server.Model, Listed(ids));
                return;
            }

            if (_probe is not null && await _probe(server) is { } failure)
            {
                Status = ServerMessages.Describe(failure, server, _path);
                return;
            }

            Status = ids is null ? L["Server_NoModelList"] : L.Format("Server_Connected", Listed(ids));
        }
        catch (ServerException e)
        {
            Status = ServerMessages.Describe(e, server, ModelsPath);
        }
        finally
        {
            Checking = false;
        }
    }

    // Null when the server has no list to give (whisper.cpp answers 404).
    private static async Task<List<string>?> ListModelsAsync(ServerTarget server)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Root + ModelsPath);
        string body;
        try
        {
            body = await ServerHttp.SendAsync(Http, request, server);
        }
        catch (ServerException e) when (e.Problem == ServerProblem.NotFound)
        {
            return null;
        }

        return ServerHttp.Read(body, root =>
            root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray()
                    .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                    .OfType<string>().ToList()
                : null);
    }

    // Speaches lists every model it could fetch, hundreds of them.
    private static string Listed(List<string> ids) =>
        string.Join(", ", ids.Take(ListedModels)) + (ids.Count > ListedModels ? ", …" : "");
}

public static class ServerMessages
{
    public static string Describe(ServerException e, ServerTarget? server, string path)
    {
        var l = Localizer.Instance;
        var where = server?.Root.Authority ?? "";
        var detail = e.Detail ?? "";
        return e.Problem switch
        {
            ServerProblem.Unreachable => l.Format("Server_ErrorUnreachable", where)
                                         + (OperatingSystem.IsMacOS() ? " " + l["Server_ErrorLocalNetworkMac"] : ""),
            ServerProblem.Timeout => l.Format("Server_ErrorTimeout", where),
            ServerProblem.Certificate => l.Format("Server_ErrorCertificate", where),
            ServerProblem.Unauthorized => l.Format("Server_ErrorUnauthorized", where),
            ServerProblem.NotFound => l.Format("Server_ErrorNotFound", where, server is null ? path : server.Root + path),
            ServerProblem.ModelMissing when server is { Model.Length: > 0 } =>
                l.Format("Server_ErrorModelMissing", where, server.Model),
            ServerProblem.ModelMissing or ServerProblem.Rejected => l.Format("Server_ErrorRejected", where, detail),
            ServerProblem.ServerError => l.Format("Server_ErrorServer", where, detail),
            _ => l.Format("Server_ErrorBadAnswer", where),
        };
    }
}
