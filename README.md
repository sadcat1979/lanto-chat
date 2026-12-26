# LantoChat

Клиент-серверный мессенджер для локальной сети (Windows 11): обмен сообщениями и файлами, группы, реакции, статусы доставки и прочтения, мультилогин с синхронизацией сессий, серверная и клиентская очистка данных, автообновление клиента, локализация ru/en.

## Стек

| Компонент | Технология | Обоснование |
|---|---|---|
| Сервер | ASP.NET Core 8 (Kestrel), HTTP/WebSocket, порт 7800 | Один процесс обслуживает REST API и WebSocket-хаб чата |
| БД | SQLite (Microsoft.Data.Sqlite) + Dapper | Лёгкая встраиваемая БД без отдельного сервиса; Dapper — тонкий слой над SQL без тяжёлого ORM |
| Пароли | BCrypt.Net-Next | Проверенный адаптивный хеш (bcrypt), соответствует ТЗ |
| Конфиг | config.yaml + YamlDotNet | Читаемый конфиг с секциями `cleanup` и `client_cleanup` |
| Логи | Serilog (консоль + файл с ротацией) | Ротация по дням и размеру, лимит количества файлов |
| Клиент | WPF .NET 8 + CommunityToolkit.Mvvm | Нативное Windows-приложение, MVVM, трей, Toast |
| Обновления | LantoChat.Updater (консольный helper) | Подмена exe после выхода клиента, откат по `.bak` |
| Локализация | .resx (Strings.resx / Strings.ru.resx / Strings.en.resx) + LocalizationService | Переключение языка без перезапуска |

## Структура

```
lanto-chat/
├── LantoChat.sln
└── src/
    ├── LantoChat.Shared/    # общие DTO, константы протокола, ключи ошибок
    ├── LantoChat.Server/    # ASP.NET Core: REST API + WebSocket-хаб, SQLite, config.yaml
    ├── LantoChat.Client/    # WPF-клиент
    └── LantoChat.Updater/   # helper установки обновлений
```

## Запуск сервера

```powershell
dotnet run --project src/LantoChat.Server
```

Сервер читает `config.yaml` (из текущего каталога или рядом с exe; путь можно задать `--config=...`). При отсутствии файла создаётся конфиг по умолчанию. Проверка: `GET http://localhost:7800/api/health`.

## Сборка

```powershell
dotnet build LantoChat.sln
```

## Этапы реализации

Проект разрабатывается поэтапно (27 шагов плана ТЗ); после каждого этапа выполняется коммит.
