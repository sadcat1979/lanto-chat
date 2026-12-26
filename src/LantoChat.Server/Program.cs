using LantoChat.Server.Storage;
using LantoChat.Server.Models;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Serilog;
using Serilog.Events;

// Точка входа сервера LantoChat.
// Этап 1: каркас — загрузка config.yaml, логирование с ротацией, инициализация БД, health-check.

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

    // Kestrel слушает порт из config.yaml (по умолчанию 7800).
    builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(config.Server.Port));

    // Синглтоны инфраструктуры.
    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton(new Database(ResolvePath(config.Database.Path)));
    builder.Services.AddSingleton(new ServerPaths(rootDir));

    var app = builder.Build();

    // Инициализация схемы БД (идемпотентно).
    var db = app.Services.GetRequiredService<Database>();
    await db.InitializeAsync();
    Log.Information("База данных готова: {DbPath}", db.DbFilePath);

    // Каталоги данных создаём заранее.
    Directory.CreateDirectory(ResolvePath(config.Files.StoragePath));
    Directory.CreateDirectory(ResolvePath(config.Updates.Path));

    // Health-check — используется клиентом и инсталлятором для проверки доступности сервера.
    app.MapGet("/api/health", () => Results.Ok(new
    {
        status = "ok",
        server = "LantoChat",
        protocolVersion = Protocol.Version,
        time = DateTime.UtcNow.ToString("o")
    }));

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
