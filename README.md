# LantoChat

Клиент-серверный мессенджер для локальной сети (Windows 11): обмен сообщениями и файлами, группы, реакции, статусы доставки и прочтения, мультилогин с синхронизацией сессий, серверная и клиентская очистка данных, автообновление клиента, локализация ru/en.

## Возможности

- **Сообщения**: группы (системная «Общая»/«General» — всегда первая), пагинация истории, статусы sent/delivered/read (✓/✓✓ с тултипом «Доставлено X/Y, прочитано Z/Y»).
- **Реакции**: пилюли под сообщением, быстрые реакции правым кликом, полный пикер эмодзи (цветные спрайты Twemoji).
- **Файлы**: вложения через Ctrl+V, drag&drop, папки (ZIP), превью изображений, скачивание в `Downloads\LantoChat\`, чанковая загрузка с SHA-256 и Range-докачкой.
- **Присутствие**: online/away/offline (heartbeat 15 с, away после 60 с без активности), счётчик «онлайн: N/M».
- **Мультилогин**: несколько сессий пользователя, синхронизация прочтения/непрочитанного/состава групп между сессиями, просмотр и завершение сессий.
- **Трей**: иконка приложения на панели задач и в трее; при наличии непрочитанных сообщений иконка в трее меняется (красный бейдж), сворачивание в трей, Toast-уведомления (только в основной сессии — настройка), меню трея (открыть/настройки/обновления/язык/выход).
- **Очистка**: серверная автоочистка по расписанию + server-driven очистка клиентов с отчётами по машинам и локальным fallback-расписанием.
- **Обновления**: публикация exe через админ-панель, скачивание с проверкой SHA-256, установка через `LantoChat.Updater.exe` с откатом `.bak`.
- **Локализация**: ru/en, переключение без перезапуска (настройки, трей, контекстное меню Explorer).
- **Контекстное меню Explorer**: «Отправить в LantoChat» для файлов и папок — в modern-меню Windows 11 (sparse-пакет `LantoChatShellMenu` + COM `IExplorerCommand`) и в классическом меню (HKCU, `LantoChatSend`). При отправке открывается диалог выбора получателя (чат) с поиском; подпись перезаписывается при смене языка. Пункт можно включить/выключить в настройках клиента, там же — очистка старых пунктов от предыдущих версий.

## Требования

- Windows 10/11 (клиент — WPF .NET 8).
- .NET SDK 8.0 для сборки; .NET Runtime 8.0 на машинах (для framework-dependent-сборки).
- Сервер: один компьютер в сети (порт 7800 по умолчанию, TCP/WS).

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

## Быстрый старт (из исходников)

```powershell
# 1. Собрать всё
dotnet build LantoChat.sln

# 2. Запустить сервер (порт 7800, БД и файлы — в data\ рядом с exe)
dotnet run --project src/LantoChat.Server

# 3. Запустить клиент (отдельное окно/терминал)
dotnet run --project src/LantoChat.Client
```

При первом запуске зарегистрируйтесь на экране входа: **первый зарегистрированный пользователь становится администратором**. Проверка сервера: `GET http://localhost:7800/api/health`.

## Установка

Готовые инсталляторы лежат в релизах GitHub (`dist-installer/` при локальной сборке):

| Инсталлятор | Права | Что ставит |
|---|---|---|
| `LantoChat-Server-Setup-<версия>.exe` | администратор (UAC) | сервер в `%ProgramFiles%\LantoChat\server` + Windows-служба `LantoChatServer` |
| `LantoChat-Client-Setup-<версия>.exe` | текущий пользователь | клиент, апдейтер, ярлыки, контекстное меню, sparse-пакет |

**Сервер**: после распаковки инсталлятор регистрирует службу `LantoChatServer` с автозапуском (StartupType **Automatic**, не планировщик) и проверяет результат: служба `Running`, порт слушается (из `config.yaml`, по умолчанию 7800), `GET /api/health` отвечает `{"status":"ok"}`. При любой ошибке установка сообщает журнал в `%ProgramFiles%\LantoChat\server\logs`. Управление: `Start-Service LantoChatServer` / `Stop-Service LantoChatServer`. При работе службы текущий каталог — System32, поэтому конфиг и данные берутся относительно каталога exe.

**Клиент**: `%LOCALAPPDATA%\Programs\LantoChat\client` + `%LOCALAPPDATA%\LantoChat\updater`, ярлыки на рабочий стол и в меню «Пуск», контекстное меню Explorer «Отправить в LantoChat» (sparse-пакет `LantoChatShellMenu` для modern-меню Windows 11 + классические ключи HKCU). Прав администратора не требует.

**Удаление**: инсталляторы поставляют `uninstall-server.ps1` / `uninstall-client.ps1` (Deinstall в «Установке программ»), скрипты доступны и вручную. При деинсталляции **предлагается резервная копия** в ZIP на рабочий стол: у сервера — `data` (база SQLite, файлы), у клиента — `%APPDATA%\LantoChat`, `%LOCALAPPDATA%\LantoChat` и `Downloads\LantoChat` (без апдейтера). Ответ «Нет» пропускает копию, при ошибке создания — повторный вопрос, «Нет» отменяет удаление. Клиентские данные по умолчанию сохраняются (для полного удаления — `uninstall-client.ps1 -PurgeData`).

Сборка инсталляторов:

```powershell
# 1. Дистрибутив в dist/ (Release-сборки клиента, сервера, апдейтера)
powershell -ExecutionPolicy Bypass -File installer/package.ps1

# 2. Два setup.exe в dist-installer/ (нужен Inno Setup 6)
powershell -ExecutionPolicy Bypass -File installer/build-installer.ps1
```

Установка из исходников (скрипты в `installer/`):

```powershell
# Без прав администратора: клиент + сервер (сервер сам запросит UAC для службы)
powershell -ExecutionPolicy Bypass -File installer/install.ps1

# Удаление (сервер тоже запросит UAC)
powershell -ExecutionPolicy Bypass -File installer/uninstall.ps1   # + -PurgeData для данных клиента
```

Что делает установка:

| Куда | Что |
|---|---|
| `%ProgramFiles%\LantoChat\server\` | сервер (LantoChat.Server.exe, config.yaml, data, logs) — инсталлятор сервера |
| `%LOCALAPPDATA%\Programs\LantoChat\client\` | клиент (LantoChat.Client.exe и файлы) |
| `%LOCALAPPDATA%\LantoChat\updater\` | LantoChat.Updater.exe (путь, откуда его ищет клиент при обновлении) |
| Служба `LantoChatServer` (Automatic) | автозапуск сервера при загрузке Windows |
| Рабочий стол + меню «Пуск» | ярлыки «LantoChat» и «LantoChat Server» |
| `HKCU\Software\Classes\*\shell\LantoChatSend` и `directory\shell\LantoChatSend` | контекстное меню Explorer «Отправить в LantoChat» (классическое меню) |
| `LantoChatShellMenu` (sparse-пакет из `client\LantoChat.Shell.msix`) | пункт «Отправить в LantoChat» в modern-меню Windows 11; требует доверенного сертификата `LantoChat.Shell.cer` |

Установка **не трогает** `%APPDATA%\LantoChat` (settings.json, auth.json) — переустановка сохраняет вход и настройки; при установке поверх данные сервера (`data`) и журналы сохраняются.

Контекстное меню Windows 11: пакет собирается `installer/build-shellmenu.ps1` (вызывается из `package.ps1`; нужен Windows SDK — `makeappx.exe`, `signtool.exe`). Если самоподписанный сертификат пакета не доверен, установка предупредит: в Windows 11 пункт останется только в «Показать дополнительные параметры», а классическое меню продолжит работать.

## Настройки сервера (`config.yaml`)

Файл лежит рядом с exe (или задаётся `--config=<путь>`); при отсутствии создаётся конфиг по умолчанию.

| Секция | Ключи | Назначение |
|---|---|---|
| `server` | `host`, `port` | адрес и порт (по умолчанию `0.0.0.0:7800`) |
| `database` | `path` | путь к SQLite (по умолчанию `data/lantochat.db`) |
| `files` | `storage_path`, `max_upload_size_mb` | хранилище вложений и лимит загрузки |
| `logging` | `path`, `retained_file_count`, `file_size_limit_mb`, `minimum_level` | логи с ротацией |
| `auth` | `token_ttl_days`, `bcrypt_work_factor` | срок жизни токена, стоимость bcrypt |
| `presence` | `heartbeat_interval_seconds`, `away_after_seconds` | heartbeat и переход в away |
| `sessions` | `max_sessions_per_user` | лимит сессий (0 — без ограничения) |
| `updates` | `path`, `protocol_version` | каталог публикуемых обновлений, версия протокола (несовместимость → 426) |
| `cleanup` | `enabled`, `schedule`, `retention_days`, `cleanup_orphan_files` | серверная автоочистка (по умолчанию `22:00`, 90 дней) |
| `client_cleanup` | `enabled`, `retention_days`, `schedule`, `run_when_client_connects`, `categories.*` | server-driven очистка клиентов (по умолчанию `03:00`, 30 дней, все категории) |

## Настройки клиента (`%APPDATA%\LantoChat\settings.json`)

| Ключ | Назначение |
|---|---|
| `language` | `auto` (язык ОС) / `ru` / `en` |
| `minimize_to_tray` | сворачивать в трей при закрытии окна |
| `auto_install_updates_on_exit` | устанавливать скачанное обновление при выходе |
| `notifications_enabled` | Toast-уведомления о новых сообщениях |
| `notifications_only_primary_session` | уведомления только в основной (самой ранней активной) сессии |
| `client_cleanup_enabled` | разрешить локальную очистку при недоступности сервера (fallback) |
| `client_cleanup_retention_days` | срок хранения для локального fallback-расписания |
| `shell_menu_enabled` | пункт «Отправить в LantoChat» в контекстном меню Проводника (вкл/выкл) |

## Админ-панель

Кнопка «Администрирование» в левой панели главного окна (только для роли admin). Вкладки:

- **Группы** — создание, переименование, удаление, участники (добавление/исключение).
- **Сессии** — все сессии всех пользователей (включая завершённые по фильтру), принудительное завершение (`session_terminated`).
- **Серверные данные** — статус и ручной запуск автоочистки сервера, экспорт/импорт ZIP-архива данных, публикация обновления клиента (файл, версия, минимальная версия, changelog ru/en).
- **Клиентские профили** — конфиг клиентской очистки (срок, время, категории, досылка при подключении), «Очистить сейчас во всех сессиях» / «у пользователя…», отчёты по машинам (сколько освобождено, ошибки), «Показать не отчитавшиеся сессии».

## Обновление клиента

1. В админ-панели, вкладка «Серверные данные», заполните поля и нажмите «Опубликовать» (файл `LantoChat.Client-<версия>.exe`, версия вида `1.2.3`).
2. Клиенты при проверке (трей → «Проверить обновления») получат changelog на своём языке; при `min_version` > текущей — принудительное обновление без кнопки «Отмена».
3. Скачивание идёт в `%LOCALAPPDATA%\LantoChat\updates\` с докачкой (Range/If-Range) и проверкой SHA-256 (до 3 попыток).
4. Установка: `LantoChat.Updater.exe --wait-pid=… --source=… --target=… --backup=… --sha256=… --restart` — замена после выхода клиента, откат `.bak` при сбое. Настройка `auto_install_updates_on_exit` устанавливает скачанное обновление при обычном выходе.
5. Несовместимая версия протокола → ответ 426, клиент сообщит о необходимости обновления сервера.

## Очистка данных

- **Серверная** (`cleanup` в config.yaml): ежедневно в `schedule` удаляет сообщения/статусы/реакции старше `retention_days` (мягкое удаление), файлы без ссылок; в админке — статус (следующий запуск, что будет удалено) и кнопка «Очистить сейчас».
- **Клиентская** (`client_cleanup`): сервер рассылает `cleanup_command` всем активным сессиям (или конкретному пользователю); клиент чистит выбранные категории и присылает `cleanup_report` (команда, машина, освобождено байт, удалено по категориям, ошибки ≤4 КБ). Конфиг раздаётся при подключении (`cleanup_config_update`); при недоступном сервере клиент использует локальное расписание из `settings.json` и досылает отчёт позже. Защита: `settings.json`, `auth.json`, `drafts\`, `updater\`, валидные `updates\*.exe` и активный лог не удаляются никогда; занятые файлы и активные передачи не прерываются.

## Мультилогин и сессии

- Одновременно можно работать с нескольких машин; каждая сессия видна в профиле (машина, IP, ОС, версия клиента, подключение/активность/последняя очистка).
- Прочтение сообщения, непрочитанные, состав групп синхронизируются между сессиями (`message_read_sync`, `unread_changed`, `group_membership_changed`).
- Администратор может завершить чужую сессию из профиля или админ-панели.
- Лимит одновременных сессий: `sessions.max_sessions_per_user` (0 — без лимита); при превышении клиент получает ошибку `session.limit_reached`.

## Тесты

```powershell
dotnet run --project tests/LantoChat.Client.Tests
```

Интеграционные проверки (аутентификация, группы, сообщения, статусы, реакции, вложения/Range, мультилогин) — на чистой БД сервера; вывод завершается `ALL PASSED`.

## Структура проекта

```
lanto-chat/
├── LantoChat.sln
├── installer/               # package.ps1, build-shellmenu.ps1, install/uninstall (client/server),
│                            # innosetup/ (server.iss, client.iss), build-installer.ps1
├── tests/
│   └── LantoChat.Client.Tests/   # интеграционные C#-тесты
└── src/
    ├── LantoChat.Shared/    # общие DTO, константы протокола, ключи ошибок
    ├── LantoChat.Server/    # ASP.NET Core: REST API + WebSocket-хаб, SQLite, config.yaml
    ├── LantoChat.Client/    # WPF-клиент (окна, трей, очистка, обновления, локализация)
    ├── LantoChat.ShellExt/  # COM IExplorerCommand: пункт modern-меню Windows 11 (comhost)
    └── LantoChat.Updater/   # helper установки обновлений
```

## Ограничения (не входит в задачу)

Звонки/видео/шаринг экрана, Linux/macOS-клиенты, федерация, E2E-шифрование, кастомизация реакций, автообновление сервера, дополнительные локализации помимо ru/en, геолокация.

## Этапы реализации

Проект разрабатывается поэтапно (31 шаг плана ТЗ); после каждого этапа выполняется коммит.

## Лицензия

Проект распространяется по лицензии MIT — см. [LICENSE](LICENSE).
