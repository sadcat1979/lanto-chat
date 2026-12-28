using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using LantoChat.Server.Api;
using LantoChat.Server.Models;
using LantoChat.Server.Security;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authentication;
using Serilog;
using Serilog.Events;

// Точка входа сервера LantoChat.
// Этап 2: пользователи, авторизация, роли, системная группа "general" и запреты для неё.

// Dapper: маппинг колонок snake_case (display_name) в свойства PascalCase (DisplayName).
DefaultTypeMap.MatchNamesWithUnderscores = true;

var baseDir = AppContext.BaseDirectory;

// Порядок поиска config.yaml: аргумент --config=<путь>, затем текущий каталог, затем каталог exe.
var configPath = args.FirstOrDefault(a => a.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))?.Substring("--config=".Length);
if (string.IsNullOrWhiteSpace(configPath))
{
    var inCwd = Path.Combine(Directory.GetCurrentDirectory(), "config.yaml");
    configPath = File.Exists(inCwd) ? inCwd : Path.Combine(baseDir, "config.yaml");
}
configPath = Path.GetFullPath(configPath);
var rootDir = Path.GetDirectoryName(configPath)!;

// Загружаем конфиг (если файла нет — создаётся с настройками по умолчанию).
var config = ConfigLoader.LoadOrCreate(configPath);

// Относительные пути из конфига разрешаем относительно каталога конфигурации.
string ResolvePath(string path) => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(rootDir, path));

// Логирование Serilog: консоль + файл с ежедневной ротацией и ограничением размера.
var logPath = ResolvePath(config.Logging.Path);
Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
var minLevel = Enum.TryParse<LogEventLevel>(config.Logging.MinimumLevel, ignoreCase: true, out var parsedLevel)
    ? parsedLevel
    : LogEventLevel.Information;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Is(minLevel)
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: logPath,
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: config.Logging.RetainedFileCount,
        fileSizeLimitBytes: Math.Max(1, config.Logging.FileSizeLimitMb) * 1024L * 1024L,
        rollOnFileSizeLimit: true,
        shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

try
{
    Log.Information("Запуск сервера LantoChat. Конфиг: {ConfigPath}, каталог данных: {RootDir}", configPath, rootDir);

    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();

    // Работа в качестве Windows-службы LantoChatServer (автозапуск при загрузке) либо
    // обычного консольного приложения — UseWindowsService сам определяет режим запуска.
    // При работе службы текущий каталог — System32, поэтому конфиг и данные берутся
    // относительно каталога exe (порядок поиска config.yaml выше).
    builder.Host.UseWindowsService(options => options.ServiceName = "LantoChatServer");

    // Kestrel слушает порт из config.yaml (по умолчанию 7800).
    builder.WebHost.ConfigureKestrel(options =>
    {
        // server.host: 0.0.0.0 / :: / * — все интерфейсы, localhost — только loopback,
        // иначе конкретный IP-адрес. Раньше host игнорировался и сервер всегда слушал все интерфейсы.
        var host = config.Server.Host?.Trim();
        if (string.IsNullOrEmpty(host) || host is "0.0.0.0" or "::" or "*")
        {
            options.ListenAnyIP(config.Server.Port);
        }
        else if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            options.ListenLocalhost(config.Server.Port);
        }
        else if (IPAddress.TryParse(host, out var address))
        {
            options.Listen(address, config.Server.Port);
        }
        else
        {
            Log.Warning("Некорректный server.host «{Host}»; используются все интерфейсы", host);
            options.ListenAnyIP(config.Server.Port);
        }
        // Импорт ZIP-архива может быть большим (вложения); загрузка файлов идёт чанками по 512 КБ.
        options.Limits.MaxRequestBodySize = 8L * 1024 * 1024 * 1024;
    });

    // Инфраструктура и секции конфигурации (доступны сервисам через DI).
    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton(config.Auth);
    builder.Services.AddSingleton(config.Presence);
    builder.Services.AddSingleton(config.Sessions);
    builder.Services.AddSingleton(config.Files);
    builder.Services.AddSingleton(config.Cleanup);
    builder.Services.AddSingleton(config.ClientCleanup);
    builder.Services.AddSingleton(config.Updates);
    builder.Services.AddSingleton(new Database(ResolvePath(config.Database.Path)));
    builder.Services.AddSingleton(new ServerPaths(rootDir));
    builder.Services.AddSingleton(new ConfigFileRef(configPath));

    // Репозитории и сервисы.
    builder.Services.AddSingleton<UserRepository>();
    builder.Services.AddSingleton<GroupRepository>();
    builder.Services.AddSingleton<MessageRepository>();
    builder.Services.AddSingleton<ReceiptRepository>();
    builder.Services.AddSingleton<ReactionRepository>();
    builder.Services.AddSingleton<SessionRepository>();
    builder.Services.AddSingleton<AttachmentRepository>();
    builder.Services.AddSingleton<CleanupRepository>();
    builder.Services.AddSingleton<ClientCleanupRepository>();
    builder.Services.AddSingleton<ServerSettingsRepository>();
    builder.Services.AddSingleton<GeneralNotificationSettings>();
    builder.Services.AddSingleton<PasswordHasher>();
    builder.Services.AddSingleton<TokenService>();
    builder.Services.AddSingleton<AuthService>();
    builder.Services.AddSingleton<ReceiptService>();
    builder.Services.AddSingleton<ReactionService>();
    builder.Services.AddSingleton<MessageService>();
    builder.Services.AddSingleton<ConnectionManager>();
    builder.Services.AddSingleton<SessionService>();
    builder.Services.AddSingleton<SessionSyncService>();
    builder.Services.AddSingleton<FileStorageService>();
    builder.Services.AddSingleton<ChatWebSocketHandler>();
    builder.Services.AddSingleton<GroupService>();
    builder.Services.AddSingleton<ClientUpdateService>();
    builder.Services.AddSingleton<BackupService>();
    builder.Services.AddSingleton<ServerCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ServerCleanupService>());
    builder.Services.AddSingleton<ClientCleanupDispatchService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ClientCleanupDispatchService>());
    builder.Services.AddHostedService<PresenceMonitorService>();

    // Контроллеры REST API с едиными JSON-настройками.
    // Null-поля (например, name = null у системной группы) передаются явно.
    builder.Services.AddControllers().AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        o.JsonSerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });

    // Аутентификация по Bearer-токену (заголовок Authorization).
    builder.Services.AddAuthentication(TokenAuthenticationHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, TokenAuthenticationHandler>(TokenAuthenticationHandler.SchemeName, _ => { });
    builder.Services.AddAuthorization();

    var app = builder.Build();

    // Инициализация схемы БД (идемпотентно).
    var db = app.Services.GetRequiredService<Database>();
    await db.InitializeAsync();
    Log.Information("База данных готова: {DbPath}", db.DbFilePath);

    // Каталоги данных создаём заранее.
    Directory.CreateDirectory(ResolvePath(config.Files.StoragePath));
    Directory.CreateDirectory(ResolvePath(config.Updates.Path));

    // Незавершённые загрузки прошлого запуска недокачиваемы (состояние в памяти потеряно) — удаляем.
    app.Services.GetRequiredService<FileStorageService>().CleanupStaleUploads();

    // Системная группа "general" должна существовать до первого запроса.
    await app.Services.GetRequiredService<GroupService>().EnsureSystemGroupAsync();

    // На пустой базе создаём первого администратора LanChatAdmin с временным паролем.
    await app.Services.GetRequiredService<AuthService>().EnsureDefaultAdminAsync();

    // После перезапуска сервера живых сессий нет — прошлые помечаем неактивными.
    await app.Services.GetRequiredService<SessionService>().DeactivateAllOnStartupAsync();

    // Конвейер обработки запросов.
    app.UseMiddleware<ExceptionHandlingMiddleware>();
    app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
    app.UseAuthentication();
    app.UseAuthorization();

    // WebSocket-хаб чата: /ws?token=<токен>.
    app.Map(Protocol.WebSocketPath, wsApp =>
    {
        wsApp.Run(ctx => ctx.RequestServices.GetRequiredService<ChatWebSocketHandler>().HandleAsync(ctx));
    });

    // Health-check — используется клиентом и инсталлятором для проверки доступности сервера.
    app.MapGet("/api/health", () => Results.Ok(new
    {
        status = "ok",
        server = "LantoChat",
        protocolVersion = Protocol.Version,
        time = DateTime.UtcNow.ToString("o")
    }));

    app.MapControllers();

    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Сервер аварийно завершился");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

return 0;

/// <summary>Каталог, относительно которого разрешаются пути из config.yaml.</summary>
public sealed record ServerPaths(string RootDir);
