using Planar.API.Common;
using Planar.API.Common.Entities;
using Planar.CLI.Attributes;
using Planar.CLI.CliGeneral;
using Planar.CLI.DataProtect;
using Planar.CLI.Entities;
using Planar.CLI.General;
using Planar.CLI.Proxy;
using RestSharp;
using Spectre.Console;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.CLI.Actions;

[Module("service", "operate service, check alive, list calendars and more")]
public class ServiceCliActions : BaseCliAction<ServiceCliActions>
{
    private const string c_service = "service";

    [Action("apply")]
    public static async Task<CliActionResponse> Apply(CliApplyRequest request, CancellationToken cancellationToken = default)
    {
        return await Apply(c_service, request, cancellationToken);
    }

    [Action("agents")]
    public static async Task<CliActionResponse> GetAgents(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/agents", Method.Get);
        var result = await RestProxy.Invoke<List<AgentModel>>(restRequest, cancellationToken);
        var table = CliTableExtensions.GetTable(result.Data);
        return new CliActionResponse(result, table);
    }

    [Action("halt")]
    public static async Task<CliActionResponse> StopScheduler(CancellationToken cancellationToken = default)
    {
        if (!ConfirmAction("halt (stop) planar service")) { return CliActionResponse.Empty; }

        var restRequest = new RestRequest("service/halt", Method.Post);
        return await Execute(restRequest, cancellationToken);
    }

    [Action("start")]
    public static async Task<CliActionResponse> StartScheduler(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/start", Method.Post);
        return await Execute(restRequest, cancellationToken);
    }

    [Action("info")]
    public static async Task<CliActionResponse> GetInfo(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest(c_service, Method.Get);
        var result = await RestProxy.Invoke<AppSettingsInfo>(restRequest, cancellationToken);

        var data =
            result.Data == null ?
            [] :
            new List<CliDumpObject>
            {
                     new (result.Data.Authentication){ Title=nameof(result.Data.Authentication) },
                     new (result.Data.Cluster){ Title=nameof(result.Data.Cluster) },
                     new (result.Data.Database){ Title=nameof(result.Data.Database) },
                     new (result.Data.General){ Title=nameof(result.Data.General) },
                     new (result.Data.Retention){ Title=nameof(result.Data.Retention) },
                     new (result.Data.Monitor){ Title=nameof(result.Data.Monitor) },
                     new (result.Data.Protection) { Title = nameof(result.Data.Protection)},
            };

        return new CliActionResponse(result, data);
    }

    [Action("connectors")]
    public static async Task<CliActionResponse> GetConnectors(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest(c_service, Method.Get);
        var result = await RestProxy.Invoke<AppSettingsInfo>(restRequest, cancellationToken);

        var data =
            result.Data == null || result.Data.Connectors == null ?
            [] :
            new List<CliDumpObject>
            {
                new (Coalcase(result.Data.Connectors.RabbitMq, Empty)) { Title = nameof(result.Data.Connectors.RabbitMq)},
                new (Coalcase(result.Data.Connectors.Redis, Empty)) { Title = nameof(result.Data.Connectors.Redis)},
                new (Coalcase(result.Data.Connectors.Rest, Empty)) { Title = nameof(result.Data.Connectors.Rest)},
                new (Coalcase(result.Data.Connectors.Smtp, Empty)) { Title = nameof(result.Data.Connectors.Smtp)},
                new (Coalcase(result.Data.Connectors.Teams, Empty)) { Title = nameof(result.Data.Connectors.Teams)},
                new (Coalcase(result.Data.Connectors.Telegram, Empty)) { Title = nameof(result.Data.Connectors.Telegram)},
                new (Coalcase(result.Data.Connectors.TwilioSms, Empty)) { Title = nameof(result.Data.Connectors.TwilioSms)},
            };

        return new CliActionResponse(result, data);
    }

    private static object? Coalcase(object? obj1, object? obj2)
    {
        if (obj1 != null) { return obj1; }
        return obj2;
    }

    public record EmptyConnector
    {
        [DisplayFormat(SpecialFormat = SpecialFormat.Warning)]
        public string NotDefined { get; set; } = "-";
    }

    private  readonly static EmptyConnector Empty = new EmptyConnector();

    [Action("version")]
    public static async Task<CliActionResponse> GetVersion(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/version", Method.Get);
        var result = await RestProxy.Invoke<string>(restRequest, cancellationToken);

        if (result.IsSuccessful && result.Data != null)
        {
            var versionData = new CliVersionData
            {
                ServiceVersion = result.Data,
                CliVersion = Program.Version
            };

            var table = CliTableExtensions.GetTable(versionData);
            return new CliActionResponse(result, table);
        }

        return new CliActionResponse(result);
    }

    [Action("hc")]
    [Action("health-check")]
    public static async Task<CliActionResponse> HealthCheck(CancellationToken cancellationToken = default)
    {
        const string separator = "-------------------";
        var restRequest = new RestRequest("service/health-check", Method.Get);
        var result = await RestProxy.Invoke(restRequest, cancellationToken);
        var content = result.Content ?? string.Empty;
        var stringJson = content.StartsWith('\"');
        if (result.ContentType?.Contains(MediaTypeNames.Text.Plain) == true || stringJson)
        {
            if (result.IsSuccessful)
            {
                AnsiConsole.MarkupLine($"[green]{separator}\r\nplanar is healthy\r\n{separator}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]{separator}\r\nplanar is unhealthy\r\n{separator}[/]");
            }

            if (stringJson) { content = JsonSerializer.Deserialize<string>(content); }
            return new CliActionResponse(null, content);
        }
        else
        {
            var data = JsonSerializer.Deserialize<ServiceHealthCheckResponse>(content);
            var table = CliTableExtensions.GetTable(data);
            return new CliActionResponse(null, table);
        }
    }

    [Action("env")]
    public static async Task<CliActionResponse> GetEnvironment(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest(c_service, Method.Get);
        var result = await RestProxy.Invoke<AppSettingsInfo>(restRequest, cancellationToken);
        return new CliActionResponse(result, message: result.Data?.General.Environment);
    }

    [Action("log-level")]
    public static async Task<CliActionResponse> GetLogLevel(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest(c_service, Method.Get);
        var result = await RestProxy.Invoke<AppSettingsInfo>(restRequest, cancellationToken);
        return new CliActionResponse(result, message: result.Data?.General.LogLevel);
    }

    [Action("calendars")]
    public static async Task<CliActionResponse> GetAllCalendars(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/calendars", Method.Get);
        var result = await RestProxy.Invoke<List<string>>(restRequest, cancellationToken);
        var table = CliTableExtensions.GetCalendarsTable(result.Data);
        return new CliActionResponse(result, table);
    }

    [Action("login")]
    public static async Task<CliActionResponse> Login(CancellationToken cancellationToken = default)
    {
        var request = await FillLoginRequest();
        var response = await InnerLogin(request, cancellationToken);
        if (response.Response.IsSuccessful)
        {
            ConnectUtil.Current = new DataProtect.LoginData
            {
                DisplayName = request.Key,
                Color = request.Color,
                Host = request.Host,
                Port = request.Port,
                SecureProtocol = request.SecureProtocol,
                Username = request.Username,
                Password = request.Password,
                Token = LoginProxy.Token,
                Role = LoginProxy.Role
            };
        }

        return response;
    }

    [Action("delete-login")]
    public static async Task<CliActionResponse> DeleteLogin(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var login = await SelectLoginForDelete();
        if (login != null)
        {
            if (!ConfirmAction($"delete login '{login.DisplayName.EscapeMarkup()}'")) { return CliActionResponse.Empty; }

            await ConnectUtil.DeleteLogin(login);
        }

        return await Task.FromResult(CliActionResponse.Empty);
    }

    [Action("list-logins")]
    public static async Task<CliActionResponse> ListLogins(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var logins = await ConnectUtil.GetLogins();
        var table = CliTableExtensions.GetTable(logins);
        return new CliActionResponse(CliActionResponse.Empty.Response, table);
    }

    [Action("save-login")]
    public static async Task<CliActionResponse> SaveLogin(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = FillSaveLoginRequest();
        if (string.IsNullOrWhiteSpace(request.DisplayName)) { throw new CliException("display name is required"); }
        request.DisplayName = request.DisplayName.Trim();
        if (request.DisplayName.Length < 3) { throw new CliException("display name must be at least 3 characters long"); }
        if (request.DisplayName.Length > 50) { throw new CliException("display name must be at most 50 characters long"); }
        if (request.Expire < DateTime.Now.AddMinutes(10)) { throw new CliException("expire must be at least 10 minutes from now"); }

        var loginData = new DataProtect.LoginData
        {
            DisplayName = request.DisplayName,
            Expire = request.Expire,
            Color = ConnectUtil.Current.Color,
            Host = ConnectUtil.Current.Host,
            Port = ConnectUtil.Current.Port,
            SecureProtocol = ConnectUtil.Current.SecureProtocol,
            Username = ConnectUtil.Current.Username,
            Password = ConnectUtil.Current.Password,
            Token = LoginProxy.Token,
            Role = LoginProxy.Role
        };

        await ConnectUtil.Save(loginData);

        return CliActionResponse.Empty;
    }

    [Action("logout")]
    public static async Task<CliActionResponse> Logout(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        LoginProxy.Logout();
        ConnectUtil.Current = DataProtect.LoginData.Default;
        RestProxy.Flush();
        return await Task.FromResult(CliActionResponse.Empty);
    }

    [Action("flush-logins")]
    public static async Task<CliActionResponse> FlushLogins(CancellationToken cancellationToken = default)
    {
        if (!ConfirmAction("flush (delete) all logins")) { return CliActionResponse.Empty; }

        cancellationToken.ThrowIfCancellationRequested();
        await ConnectUtil.DeleteAllLogins();
        return await Task.FromResult(CliActionResponse.Empty);
    }

    [Action("login-color")]
    public static async Task<CliActionResponse> LoginColor(CliLoginColorRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (request.Color == null)
        {
            var colorType = typeof(CliColors);
            var options = CliActionMetadata.GetEnumOptions(colorType);
            var colorText = PromptSelection(options, "color");
            var parse = CliArgumentsUtil.ParseEnum(colorType, colorText);
            if (parse != null)
            {
                request.Color = (CliColors)parse;
            }
        }

        ConnectUtil.Current.Color = request.Color.GetValueOrDefault();
        return await Task.FromResult(CliActionResponse.Empty);
    }

    [Action("security-audits")]
    public static async Task<CliActionResponse> GetSecurityAudits(CliGetSecurityAuditsRequest request, CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/security-audits", Method.Get);

        if (request.FromDate > DateTime.MinValue)
        {
            restRequest.AddQueryParameter("fromDate", request.FromDate);
        }

        if (request.ToDate > DateTime.MinValue)
        {
            restRequest.AddQueryParameter("toDate", request.ToDate);
        }

        restRequest.AddQueryParameter("ascending", request.Ascending);
        restRequest.AddQueryPagingParameter(request);

        var result = await RestProxy.Invoke<PagingResponse<SecurityAuditModel>>(restRequest, cancellationToken);
        var table = CliTableExtensions.GetTable(result.Data);
        return new CliActionResponse(result, table);
    }

    [Action("working-hours")]
    public static async Task<CliActionResponse> GetWorkingHours(CliGetWorkingHoursRequest request, CancellationToken cancellationToken = default)
    {
        WorkingHoursModel? data = null;
        RestResponse response;

        if (string.IsNullOrEmpty(request.Calendar))
        {
            var restRequest = new RestRequest("service/working-hours", Method.Get);
            var result = await RestProxy.Invoke<IEnumerable<WorkingHoursModel>>(restRequest, cancellationToken);
            response = result;
            if (result.Data == null) { return new CliActionResponse(response); }

            if (result.Data.Count() > 1)
            {
                var calendar = PromptSelection(result.Data.Select(r => r.CalendarName), "calendar");
                data = result.Data.FirstOrDefault(r => r.CalendarName == calendar);
            }
            else
            {
                data = result.Data.First();
            }
        }
        else
        {
            var restRequest = new RestRequest("service/working-hours/{calendar}", Method.Get);
            restRequest.AddUrlSegment("calendar", request.Calendar);
            var result = await RestProxy.Invoke<WorkingHoursModel>(restRequest, cancellationToken);
            response = result;
            data = result.Data;
        }

        var table = CliTableExtensions.GetTable(data);
        return new CliActionResponse(response, table);
    }

    [Action("create-cryptography-key")]
    public static async Task<CliActionResponse> CreateCryptographyKey(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = Aes256Cipher.GenerateKey();
        var table = CliTableExtensions.GetTable(key);
        var response = CliActionResponse.GetGenericSuccessRestResponse();
        return await Task.FromResult(new CliActionResponse(response, table));
    }

    private const string encryptKey = "encrypted:";

    [Action("encrypt-settings")]
    public static async Task<CliActionResponse> EncryptSettings(CliEncryptAppsettingsRequest request, CancellationToken cancellationToken = default)
    {
        FillRequiredFilename(request, nameof(request.Filename), allowFolder: false);
        cancellationToken.ThrowIfCancellationRequested();
        var filename = request.Filename ?? string.Empty;
        var text = await File.ReadAllTextAsync(filename, cancellationToken);
        if (text.StartsWith(encryptKey))
        {
            throw new CliException("file already encrypted");
        }

        var key = Cryptographic(request);
        var aes = new Aes256Cipher(key);
        var encrypted = $"{encryptKey}{aes.Encrypt(text)}";
        await File.WriteAllTextAsync(filename, encrypted, cancellationToken);
        var response = CliActionResponse.GetGenericSuccessRestResponse();
        return await Task.FromResult(new CliActionResponse(response));
    }

    [Action("decrypt-settings")]
    public static async Task<CliActionResponse> DecryptSettings(CliEncryptAppsettingsRequest request, CancellationToken cancellationToken = default)
    {
        FillRequiredFilename(request, nameof(request.Filename), allowFolder: false);
        cancellationToken.ThrowIfCancellationRequested();
        var filename = request.Filename ?? string.Empty;
        var text = await File.ReadAllTextAsync(filename, cancellationToken);
        if (!text.StartsWith(encryptKey))
        {
            throw new CliException("file is not encrypted");
        }

        var key = Cryptographic(request);
        text = text[encryptKey.Length..];
        var aes = new Aes256Cipher(key);
        var decrypted = aes.Decrypt(text);
        await File.WriteAllTextAsync(filename, decrypted, cancellationToken);
        var response = CliActionResponse.GetGenericSuccessRestResponse();
        return await Task.FromResult(new CliActionResponse(response));
    }

    [Action("manifest")]
    [NullRequest]
    public static async Task<CliActionResponse> GetManifest(CliGetJobFileRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            var wrapper = await GetCliGetJobTypesRequest(cancellationToken);
            if (!wrapper.IsSuccessful || wrapper.Request == null)
            {
                return new CliActionResponse(wrapper.FailResponse);
            }

            request = wrapper.Request;
        }

        if (!request.Name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            request.Name += ".yml";
        }

        var restRequest = new RestRequest("service/manifest/{name}", Method.Get)
            .AddUrlSegment("name", request.Name);

        var result = await RestProxy.Invoke<string>(restRequest, cancellationToken);

        return new CliActionResponse(result, result.Data);
    }

    [Action("manifests")]
    public static async Task<CliActionResponse> GetAllManifest(CancellationToken cancellationToken = default)
    {
        var restRequest = new RestRequest("service/manifests", Method.Get);

        var result = await RestProxy.Invoke<IEnumerable<string>>(restRequest, cancellationToken);
        return new CliActionResponse(result, result.Data);
    }

    private static async Task<RequestBuilderWrapper<CliGetJobFileRequest>> GetCliGetJobTypesRequest(CancellationToken cancellationToken)
    {
        var restRequest = new RestRequest("service/manifests", Method.Get);

        var result = await RestProxy.Invoke<IEnumerable<string>>(restRequest, cancellationToken);
        if (!result.IsSuccessful)
        {
            return new RequestBuilderWrapper<CliGetJobFileRequest> { FailResponse = result };
        }

        var selectedItem = PromptSelection(result.Data, "manifest name") ?? string.Empty;
        var request = new CliGetJobFileRequest { Name = selectedItem };
        return new RequestBuilderWrapper<CliGetJobFileRequest> { Request = request };
    }

    private static string Cryptographic(CliEncryptAppsettingsRequest request)
    {
        var fi = new FileInfo(request.Filename ?? string.Empty);
        if (!fi.Exists)
        {
            throw new CliException($"file {fi.FullName} not found");
        }

        if (!fi.Extension.Equals(".yml", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"file {fi.FullName} is not yml file");
        }

        var key = Environment.GetEnvironmentVariable(Consts.CryptographyKeyVariableKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new CliException(
                $"""
                    Environment variable {Consts.CryptographyKeyVariableKey} not found.
                    You can create new key with cli command: service create-cryptography-key
                    Then set the key in environment variable (i.e. setx {Consts.CryptographyKeyVariableKey} <generated_key>)
                    """
                );
        }

        return key;
    }

    private static async Task<DataProtect.LoginData?> SelectLogin()
    {
        var savedLogins = await ConnectUtil.GetLogins();
        if (savedLogins.Count == 0) { return null; }

        var menu =
            savedLogins.Select(l =>
                new CliSelectItem<DataProtect.LoginData>
                {
                    DisplayName = l.DisplayMarkup,
                    Value = l
                })
            .ToList();

        menu.Add(new CliSelectItem<DataProtect.LoginData>
        {
            DisplayName = $"[{CliFormat.WarningColor}]<other...>[/]",
            Value = null
        });

        var selectedLogin = CliPromptUtil.PromptSelection(menu, "a saved login or <other...>", writeSelection: true, throwWarning: true);
        return selectedLogin?.Value;
    }

    private static async Task<DataProtect.LoginData?> SelectLoginForDelete()
    {
        var savedLogins = await ConnectUtil.GetLogins();
        if (savedLogins.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]no saved logins found[/]");
            return null;
        }

        var menu =
            savedLogins.Select(l =>
                new CliSelectItem<DataProtect.LoginData>
                {
                    DisplayName = l.DisplayMarkup,
                    Value = l
                });

        var selectedLogin = CliPromptUtil.PromptSelection(menu, "a saved login", writeSelection: true, throwWarning: true);
        return selectedLogin?.Value;
    }

    public static async Task AutoLogin(bool interactive, Task<IReadOnlyList<DataProtect.LoginData>> savedLoginsTask)
    {
        var savedLogins = await savedLoginsTask;
        DataProtect.LoginData login;

        if (savedLogins.Count == 0)
        {
            login = DataProtect.LoginData.Default;
        }
        else if (savedLogins.Count == 1)
        {
            login = savedLogins[0];
        }
        else if (!interactive)
        {
            login = DataProtect.LoginData.Default;
        }
        else
        {
            var menu =
                savedLogins.Select(l =>
                new CliSelectItem<DataProtect.LoginData>
                {
                    DisplayName = l.DisplayMarkup,
                    Value = l
                });

            var selectedLogin = CliPromptUtil.PromptSelection(menu, "select a saved login", writeSelection: false, throwWarning: false);
            var selected =
                selectedLogin != null &&
                !selectedLogin.IsCancelItem &&
                selectedLogin.Value != null;

            var value =
                selected ?
                selectedLogin!.Value! :
                DataProtect.LoginData.Default;

            login = value;
        }

        _ = LoginProxy.Login(new Proxy.LoginData
        {
            Host = login.Host,
            Port = login.Port,
            SecureProtocol = login.SecureProtocol,
            Username = login.Username,
            Password = login.Password,
        }, cancellationToken: CancellationToken.None);
        LoginProxy.SetLoginData(login);
        ConnectUtil.Current = login;
    }

    private static CliSaveLoginRequest FillSaveLoginRequest()
    {
        var request = new CliSaveLoginRequest
        {
            DisplayName = CollectCliValue(new CollectCliValueParameters
            {
                Field = "display name",
                Required = true,
                MinLength = 3,
                MaxLength = 50
            }) ?? string.Empty,

            Expire = CliPromptUtil.PromptForDate("expire")
        };

        return request;
    }

    private static async Task<CliLoginRequest> FillLoginRequest()
    {
        const string regexTemplate = "^((6553[0-5])|(655[0-2][0-9])|(65[0-4][0-9]{2})|(6[0-4][0-9]{3})|([1-5][0-9]{4})|([0-5]{0,5})|([0-9]{1,4}))$";

        var request = new CliLoginRequest();
        var savedLogin = await SelectLogin();
        if (savedLogin != null)
        {
            return new CliLoginRequest
            {
                Color = savedLogin.Color,
                Host = savedLogin.Host,
                Password = savedLogin.Password,
                Port = savedLogin.Port,
                SecureProtocol = savedLogin.SecureProtocol,
                Username = savedLogin.Username
            };
        }

        var cliColorTask = ConnectUtil.GetLoginColor(request.Key);
        request.Host = CollectCliValue(new CollectCliValueParameters
        {
            Field = "host",
            Required = true,
            MinLength = 1,
            MaxLength = 50,
            DefaultValue = ConnectUtil.DefaultHost
        }) ?? string.Empty;

        if (request.Port == 0)
        {
            request.Port = int.Parse(CollectCliValue(new CollectCliValueParameters
            {
                Field = "port",
                Required = true,
                MinLength = 1,
                MaxLength = 5,
                Regex = regexTemplate,
                RegexErrorMessage = "invalid port",
                DefaultValue = ConnectUtil.DefaultPort.ToString()
            }) ?? ConnectUtil.DefaultPort.ToString());
        }

        if (string.IsNullOrEmpty(request.Username))
        {
            request.Username = CollectCliValue(new CollectCliValueParameters
            {
                Field = "username",
                Required = false,
                MinLength = 2,
                MaxLength = 50
            });
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            request.Password = CollectCliValue(new CollectCliValueParameters
            {
                Field = "password",
                Required = false,
                MinLength = 2,
                MaxLength = 50,
                Secret = true
            });
        }

        if (request.Color == CliColors.Default && cliColorTask != null)
        {
            request.Color = await cliColorTask;
        }

        return request;
    }

    private static async Task<CliActionResponse> InnerLogin(CliLoginRequest request, CancellationToken cancellationToken = default)
    {
        var result = await LoginProxy.Login(request, cancellationToken);

        // Success authorize
        if (result.IsSuccessStatusCode)
        {
            Console.Title = $"{CliConsts.Title} ({LoginProxy.Role?.ToLower()})";
            _ = JobTriggerIdResolver.Refresh();
            return new CliActionResponse(result, message: $"login success ({LoginProxy.Role?.ToLower()})");
        }
        else if (result.StatusCode == HttpStatusCode.Conflict)
        {
            Console.Title = $"{CliConsts.Title} ({Roles.Anonymous.ToString().ToLower(CultureInfo.CurrentCulture)})";

            // No need to authorize
            RestProxy.Host = request.Host;
            RestProxy.Port = request.Port;
            RestProxy.SecureProtocol = request.SecureProtocol;
            RestProxy.Flush();

            LoginProxy.Logout();
            return CliActionResponse.Empty;
        }

        // Login error
        return new CliActionResponse(result);
    }
}