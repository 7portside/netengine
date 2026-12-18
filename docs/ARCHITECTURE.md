# Архитектура NetEngine

Документ для тех, кто хочет понимать, менять или проверять код. Пользовательская инструкция — в [README](../README.md).

## 1. Цели и не-цели

**Цели**

- Позволить выбрать для каждого приложения конкретное сетевое подключение (Wi-Fi, Ethernet, USB-модем, VPN-адаптер), системный маршрут или блокировку.
- Находить адаптеры автоматически, определять доступность интернета через каждый из них, показывать живое состояние.
- Не ломать интернет при падении/зависании приложения: новые сокеты должны возвращаться на системный маршрут.
- Дать управляемый обход VPN для отдельных приложений: прямое подключение через физический адаптер и защита от молчаливого перехода в VPN при обрыве.
- Оставаться полностью локальным и открытым.

**Не-цели (в текущей версии)**

- Не объединяет пропускную способность каналов (не net-merge): один TCP-сокет идёт через один адаптер.
- Не является VPN, прокси или шифратором.
- Не перехватывает DNS-запросы системной службы DNS Client.
- Не поддерживает ARM64-процессы и другие ОС.

## 2. Компоненты

```
src/NetEngine.Core
  Models/            AdapterInfo, AppRule, AppSettings, ResolvedRoute, RuntimeSnapshot, ...
  Routing/
    AdapterClassifier    тип адаптера + VPN + служебные NDIS-фильтры
    RouteResolver        чистая логика: правило + сети + VPN активен → Mode(Bind/System/Block)
    ProcessMatcher       сопоставление процессов (wildcards, путь), конфликты правил
    PresetFactory        шаблоны Steam / Torrents, выбор сети по умолчанию
  Services/
    NetworkMonitorService  адаптеры, скорости, TCP-проверки через конкретный интерфейс
    RuleStore / ConfigStore / AppPaths / LogService
    ShimChannel            запись конфигурации в shared memory (seqlock + heartbeat)
    ShimInjector           выбор x64/x86, запуск ne-inject.exe, разбор ошибок
    EngineService          процессный цикл, внедрение, маршруты, счётчики, отказы
    DiagnosticsService / AutoStartService
  Interop/
    IpHelper              GetBestInterfaceEx, setsockopt(IP_UNICAST_IF / IPV6_UNICAST_IF)
    ProcessMonitor        Toolhelp32 + QueryFullProcessImageName + GetProcessTimes
    ProcessLauncher       CreateProcessW(CREATE_SUSPENDED) + Resume/Terminate/Wait

src/NetEngine.App
  MainWindow / Views     Dashboard, Rules, Networks, Logs, Settings, RuleEditorWindow, ConfirmWindow
  ViewModels             MainViewModel + AdapterItemVm, RuleItemVm, LogEntryVm
  Services/AppHost       композиция сервисов, сохранение настроек, elevated relaunch
  Services/SingleInstance / TrayService
  Themes/Theme.xaml      тёмная тема и стили контролов (без сторонних UI-библиотек)

native/shim
  dllmain.cpp            DllMain, ShimInit(mappingName), отладочный лог
  hooks.cpp              хуки Winsock, классификация адресов, таблица сокетов, политика
  shim_shared.h          бинарный layout shared memory (общий с ShimChannel.cs)

native/injector
  injector.cpp           LoadLibraryW + ShimInit в целевом процессе
```

## 3. Поток данных

```mermaid
sequenceDiagram
    participant N as NetworkMonitorService
    participant E as EngineService
    participant R as RuleStore
    participant M as shared memory
    participant I as ne-inject.exe
    participant S as shim.dll (target)

    N->>E: AdaptersUpdated(snapshot) каждые 2 с
    R-->>E: Changed (правила)
    E->>E: ProcessMonitor.Scan()
    E->>E: ProcessMatcher.FindRule + RouteResolver.Resolve
    E->>M: CreateOrOpen("NetEngine.Shim.v1.{pid}")
    E->>M: Write(active, mode, ifIndexV4/V6, flags, names, heartbeat)
    E->>I: --pid --dll --map
    I->>S: LoadLibraryW + CreateRemoteThread(ShimInit)
    S->>M: MapViewOfFile, валидация magic/version
    S->>S: MinHook: хуки Winsock
    E->>E: RuntimeSnapshot → UI
    loop каждую секунду
        E->>M: TouchHeartbeat() + ReadCounters()
    end
    S->>M: InterlockedIncrement(bind_count/blocked_count)
```

### 3.1. Разрешение правила (`RouteResolver`)

Вход: `AppRule`, список `AdapterInfo`, флаг `vpnActive` (есть хотя бы один VPN-адаптер, который `IsVpn && IsActive`).

1. `System` → `ShimMode.System`; `Block` → `ShimMode.Block`.
2. `Adapter`:
   - адаптер найден и `IsUsable` (`IsEligible && IsActive && PrimaryIfIndex > 0 && IsAvailable`) → `Bind` с `IfIndexV4` и `IfIndexV6`.
     Оба индекса передаются, даже если у адаптера нет адресов одного из семейств: так IPv6-соединение не утечёт через VPN, а просто не установится (fail-closed на уровне shim).
   - иначе выбирается резерв:
     - `Block` → `Block`.
     - `System`: если `rule.BypassVpn && vpnActive` → `Block` с `BlockedByVpnBypass`; иначе → `System`.
     - `Adapter`: если резервный адаптер существует, не совпадает с основным и `IsUsable` → `Bind` (usedFallback); иначе → `Block`.

`IsAvailable` вычисляет `NetworkMonitorService`:

- `RequireInternetProbe == false`: `IsEligible`.
- иначе: `IsEligible`, и хотя бы одно семейство с IP имеет статус проверки `Ok` или `Unknown` (до завершения первой проверки адаптер считается доступным, чтобы не блокировать трафик на старте). `Failed` по всем семействам → `IsAvailable = false`.

### 3.2. Мониторинг сетей

`NetworkMonitorService`:

- `NetworkInterface.GetAllNetworkInterfaces()`, пропуск `Loopback` и `AdapterClassifier.IsFilterInterface` (QoS Packet Scheduler, WFP-фильтры, Native WiFi Filter и т.п., которые на некоторых системах возвращаются как отдельные интерфейсы).
- Классификация `AdapterClassifier.Classify`: Loopback → Tether-паттерны → известные виртуальные (WAN Miniport, Teredo, 6to4, IP-HTTPS, debug) → VPN-паттерны (пользовательский список + `Tunnel/Ppp`) → Wi-Fi/Ethernet.
- Адреса: IPv4 без `169.254/16` и `0.0.0.0`; IPv6 без link-local, multicast и `::`. Шлюзы и DNS собираются из `IPProperties`.
- `ifIndex` берётся из `GetIPv4Properties()` / `GetIPv6Properties()`; при выключенном семействе используется индекс другого семейства.
- `IsEligible = Up && есть IP && (VPN || есть IPv4-шлюз)`.
- `IsSystemDefault` = индекс совпадает с `GetBestInterfaceEx(1.1.1.1)` (или IPv6-цели, если IPv4 нет).
- Скорость: раз в скан считается дельта `GetIPv4Statistics().BytesReceived/BytesSent`, сглаживание 0.45/0.55, unit — Мбит/с.
- Проверка интернета: `Socket(Stream, Tcp)`, `IP_UNICAST_IF`/`IPV6_UNICAST_IF` на конкретный `ifIndex`, `ConnectAsync` к целям по очереди с таймаутом (`ProbeTargetsV4`/`V6`). Успех любого адреса семейства — `Ok`. Задачи не перекрываются (`_probing`), используют epoch для инвалидации при изменении настроек/адресов; результат пишется в `ProbeRecord` и публикуется новый снимок. При смене IP/индекса адаптера старый результат сбрасывается.
- События `NetworkChange.*` и таймер инициируют немедленный скан.

### 3.3. Движок

`EngineService` работает под одним `lock (_gate)` (таймеры используют `Monitor.TryEnter`, чтобы не копиться в очереди).

`TickLocked()`:

1. Скан процессов (`ProcessMonitor.Scan`: Toolhelp32 + `QueryFullProcessImageNameW` + `GetProcessTimes`). PID + время создания защищают от повторного использования PID.
2. Удаление подключений завершившихся процессов (shared memory освобождается).
3. Удаление записей об ошибках для исчезнувших процессов.
4. Для каждого включённого правила вычисляется `ResolvedRoute`.
5. Для каждого процесса:
   - если уже подключён и правило найдено: при изменении правила/маршрута/флагов/настроек конфигурация переписывается;
   - если подключён, но правило исчезло/выключено: режим переводится в `System` (shim остаётся в процессе);
   - если не подключён, правило включено и `AutoAttach`: попытка внедрения. Ошибки хранятся в `_failures` с временем следующей попытки (60 с при отказе в доступе, 30 с иначе), чтобы не спамить инжектор.
6. Пропускаются PID ≤ 4, собственный процесс, `System`, `Idle`, `NetEngine.exe`, `ne-inject*`.

`AttachNow(ruleId)` делает то же самое для конкретного правила без оглядки на `AutoAttach`.

`Launch(ruleId)`:

1. `CreateProcessW(CREATE_SUSPENDED)` → PID и время создания.
2. Создать shared memory, записать актуальный маршрут.
3. `ne-inject.exe --pid ...` → LoadLibrary + ShimInit.
4. При ошибке — `TerminateProcess` приостановленного процесса и исключение.
5. При успехе — `ResumeThread`, добавить `Attachment`, вернуть PID.

`Stop()`: таймеры останавливаются, каждому каналу пишется `Write(active=false, System, ...)`, каналы освобождаются. Повторный `Start()` заново подключает процессы (ShimInit умеет переинициализироваться и переключить существующий модуль на новую shared memory).

Счётчики (`bind_count`, `blocked_count`) читаются раз в секунду; при изменении публикуется `RuntimeSnapshot`.

### 3.3.1. Маршрут для всех остальных приложений (catch-all)

`AppSettings.DefaultRoute` (`DefaultRouteSettings`) задаёт необязательную политику для процессов, не подошедших ни под одно явное правило:

- `Enabled`, `AdapterId`/`AdapterNameHint`, `Fallback` (`System`/`Block`/`Adapter`), `FallbackAdapterId`, `FailClosed`.
- `ToRule()` превращает настройки в обычный `AppRule` с `TargetKind=Adapter` и фиксированным `DefaultRuleId`, поэтому маршрут вычисляется тем же `RouteResolver` (включая резерв и строгий режим). `Normalize()` выключает функцию, если целевой адаптер не выбран, и сбрасывает `Fallback=Adapter` без резервного id в `System`.
- В `TickLocked()` сначала ищется явное правило (`ProcessMatcher.FindRule`). Если оно найдено — процесс обслуживается как раньше (явные правила имеют приоритет, даже если `AutoAttach=false` — тогда процесс не подключается и не уходит в catch-all). Если явного правила нет и `DefaultRoute.Enabled`, вычисляется `defaultResolution` один раз за проход.
- Кандидаты для catch-all отбирает `CanAttachByDefault`:
  - `ShouldSkip` (PID ≤ 4, сам NetEngine, `ne-inject`, `System`, `Idle`);
  - `PathAccessible` (защищённые/другие пользователи часто недоступны для чтения пути);
  - `DefaultProcessFilter.IsExcludedProcessName` — оболочка Windows и критичные компоненты (`explorer.exe`, `SearchHost.exe`, `lsass.exe`, `dwm.exe`, `conhost.exe`, `RuntimeBroker.exe` и т.п.);
  - `ProcessOwnership.IsCurrentUser(pid)` — токен процесса содержит SID текущего пользователя (`OpenProcessToken` + `TokenUser` + `EqualSid`). Так системные службы и процессы других пользователей не затрагиваются даже при запуске NetEngine от администратора.
- Успешное внедрение создаёт `Attachment` с `RuleId=null`, `IsDefaultRoute=true`, `RuleName="Остальные приложения"`. Логи — только в `Debug`, чтобы не засорять журнал при десятках процессов. Если `defaultResolution.Mode == System` (адаптер пропал, резерв — системный маршрут), новые процессы не внедряются (это не меняет их маршрут), а уже подключённые получают режим `System` и остаются привязанными к каналу, чтобы автоматически вернуться на адаптер, когда он появится.
- Если процесс с явным правилом перестаёт ему соответствовать, но подходит под catch-all, его существующий `Attachment` переводится в `IsDefaultRoute=true` (и обратно, если появляется явное правило). При выключении catch-all все фоновые привязки переводятся в `System` и помечаются `IsDefaultRoute=false`.
- Ошибки внедрения для catch-all складываются в `_failures` с `IsDefaultRoute=true`, повтором через 300 с и **не попадают** в `RuntimeSnapshot.Failures` (UI показывает только ошибки явных правил). При смене настроек catch-all такие записи сбрасываются, чтобы повторная попытка произошла сразу. Явное правило для того же PID игнорирует фоновую запись об ошибке.
- `AttachmentInfo.IsDefaultRoute` позволяет UI отделить фоновые процессы от правил; `MainViewModel` считает по ним `DefaultAttachmentCount`, `DefaultSockets` и формирует `DefaultRouteSummary`/`Detail` для панели управления, «Приложений» и настроек. `RuleItemVm` по-прежнему фильтрует вложения по `RuleId`.

### 3.4. Shared memory (`ShimChannel` ↔ `shim_shared.h`)

Имя: `NetEngine.Shim.v1.{pid}` (session-local). Размер 4096 байт, используется 640.

| Смещение | Поле | Примечание |
|---:|---|---|
| 0 | `magic` | `0x4E454E47` («NENG») |
| 4 | `version` | 1 |
| 8 | `active` | 1 — движок управляет, 0 — остановлен |
| 12 | `mode` | 0 System, 1 Bind, 2 Block |
| 16, 20 | `if_index_v4`, `if_index_v6` | для Bind |
| 24, 28 | `has_v4`, `has_v6` | информативно |
| 32 | `skip_local` | не привязывать private LAN |
| 36 | `fail_closed` | блокировать при неудаче привязки |
| 40 | `bypass_vpn` | информативно/для будущего |
| 48 | `generation` | seqlock |
| 56, 64 | `bind_count`, `blocked_count` | счётчики |
| 72 | `last_bind_tick` | диагностика |
| 80 | `heartbeat_tick` | `GetTickCount64` движка |
| 128 | `adapter_name[64]` | UTF-16 |
| 256 | `adapter_guid[64]` | UTF-16 |
| 384 | `rule_name[128]` | UTF-16 |

Запись: `generation++` (нечётное) → поля → `heartbeat = TickCount64` → `generation++` (чётное). Чтение в shim: цикл до 16 попыток, `g1` чётное → чтение полей и heartbeat → `g2 == g1`. Если heartbeat ≤ 0, старше 5000 мс или из будущего более чем на 1000 мс — снимок превращается в `active=0, System`. `last_bind_tick` и `heartbeat` — `volatile LONG64` с выравниванием 8.

### 3.5. Winsock-хуки и политика

Хуки ставятся MinHook на экспорты `ws2_32.dll`:

- Обязательные: `socket`, `WSASocketW`, `connect`, `WSAConnect`, `sendto`, `WSASendTo`, `closesocket`, `WSAIoctl`.
- Опциональные: `WSASocketA`, `WSASendMsg`, `WSAConnectByNameW/A`, `WSAConnectByList`.

`WSAIoctl` при `SIO_GET_EXTENSION_FUNCTION_POINTER` для `WSAID_CONNECTEX` запрашивает настоящий указатель, запоминает его и возвращает приложению обёртку `Hook_ConnectEx`. Это покрывает libtorrent/asio и другие IOCP-клиенты.

`socket`/`WSASocket*` дополнительно «прогревают» привязку: если режим Bind и индекс для семейства > 0, `setsockopt` выполняется сразу. Это покрывает случай, когда приложение уже закешировало указатель `ConnectEx` до внедрения (позднее подключение): новый сокет всё равно создаётся привязанным. Хуки `connect`/`sendto`/`ConnectEx` перед вызовом реальной функции классифицируют адрес назначения и либо оставляют привязку, либо снимают её (`index = 0`) для локальных адресов.

Классификация адреса:

- `AlwaysLocal`: IPv4 loopback/0/127/8, link-local 169.254/16, multicast 224/4, 255.255.255.255, 192.0.0.0/24; IPv6 ::, ::1, ff00::/8, fe80::/10, IPv4-mapped/compatible рекурсивно. Для них привязка снимается **всегда** (иначе ломается loopback: проверено, что `IP_UNICAST_IF` на 127.0.0.1 даёт `WSAEADDRNOTAVAIL`).
- `PrivateLan`: 10/8, 172.16/12, 192.168/16, fc00::/7, fec0::/10 (а также IPv4-mapped). Если `skip_local` — идут системным маршрутом; если выключен — привязываются как интернет.
- `Internet`: всё остальное (включая 100.64/10 — CGNAT мобильных сетей).

Политика по режимам:

| Режим | Internet | PrivateLan (skip_local=1) | AlwaysLocal |
|---|---|---|---|
| System | снять нашу привязку, разрешить | снять, разрешить | снять, разрешить |
| Bind | привязать к `ifIndex`; если `setsockopt` не удался и `fail_closed` → блок; иначе `setsockopt` (−2) | снять, разрешить | снять, разрешить |
| Block | blocked_count++, `WSAENETUNREACH` | blocked_count++, `WSAENETUNREACH` | снять, разрешить |

Для Bind при `index <= 0` и `fail_closed` — блок; при `fail_closed == 0` — системный маршрут. Таблица сокетов на 8192 записи с tombstone-удалением в `closesocket` помнит применённый индекс, чтобы: (а) не звать `setsockopt` повторно, (б) снимать привязку при смене режима/локальном адресате. При переполнении таблицы политика всё равно применяется, просто без кэша.

Особенности Winsock, проверенные на Windows 10/11:

- `IP_UNICAST_IF` ожидает **сетевой** порядок байт (`htonl(ifIndex)`), `IPV6_UNICAST_IF` — **хостовый**. Перепутанный порядок даёт `WSAEINVAL`/`WSAEADDRNOTAVAIL`.
- `setsockopt(IP_UNICAST_IF)` на индекс существующего, но не маршрутизируемого адаптера успешен; `connect` затем падает с `WSAENETUNREACH`/`WSAENETDOWN` — это и используется для принудительного выбора.
- `IP_UNICAST_IF` на loopback-адресат ломает `connect`, поэтому локальные адреса обрабатываются отдельно.

### 3.6. Инжектор

`ne-inject.exe` собирается в двух разрядностях. `ShimInjector.DetectArchitecture` читает PE-заголовок цели и выбирает `x64`/`x86` (ARM64 → понятная ошибка).

Шаги:

1. `OpenProcess(PROCESS_CREATE_THREAD | QUERY_INFORMATION | VM_OPERATION | VM_WRITE | VM_READ | SUSPEND_RESUME)`; при отказе — код 10.
2. Проверка разрядности через `IsWow64Process2` (если доступна).
3. Поиск базы `kernel32.dll` в целевом процессе через Toolhelp snapshot; вычисление адреса `LoadLibraryW` как `remoteKernel32 + (localLoadLibrary - localKernel32)`.
4. `VirtualAllocEx` + `WriteProcessMemory` пути к `shim.dll`; `CreateRemoteThread(LoadLibraryW)`.
5. Поиск загруженного модуля по полному пути через `Module32First/Next` (не полагаемся на exit code потока: на x64 HMODULE может не влезть в DWORD).
6. RVA `ShimInit` вычисляется через `LoadLibraryEx(DONT_RESOLVE_DLL_REFERENCES)` + `GetProcAddress` (для x86 есть fallback `_ShimInit@4`).
7. `CreateRemoteThread(ShimInit, remoteMappingName)`; exit code 0 — успех.
8. Коды: 0 успех, 2 аргументы, 10 доступ запрещён, 11 процесс не найден, 12 память/запись, 13 LoadLibrary/модуль, 14 ошибка ShimInit, 15 таймаут ShimInit, 16 несовпадение разрядности.

`shim.dll` компилируется с `/MT` (статический CRT), зависимости — только `KERNEL32.dll` и `WS2_32.dll` (после загрузки). `DllMain` минимален: сохраняет `HMODULE`, `DisableThreadLibraryCalls`. `ShimInit` открывает shared memory (с retry), валидирует magic/version, публикует view через `InterlockedExchangePointer`, однократно инициализирует MinHook и ставит хуки. При повторном вызове (рестарт движка) view заменяется, старый не размапливается (другие потоки могут всё ещё читать его; он уже переведён в System движком).

### 3.7. Настройки, правила, журнал

- `ConfigStore`: атомарная запись через `.tmp` + `File.Move(overwrite)`, при битом JSON создаётся `.broken-*`, используются значения по умолчанию.
- `RuleStore`: все мутации нормализуют и валидируют правило, сохраняют `rules.json`, логируют и вызывают `Changed`.
- `AppSettings.Normalize()` зажимает интервалы (процессы 250–10000 мс, сети 500–30000 мс, проверка 5–600 с, таймаут 250–10000 мс), чистит списки.
- `LogService`: кольцевой буфер 1500 записей для UI, файл `logs\netengine.log` UTF-8 с ротацией 2 МБ → `.old`.
- `DiagnosticsService`: локальный ZIP с `settings.json`, `rules.json`, `adapters.json`, `environment.txt`, последними логами (до 4 МБ каждый).

### 3.8. UI

- WPF, .NET 9, без сторонних UI-пакетов. Тёмная тема в `Themes/Theme.xaml`.
- `MainViewModel` подписывается на события сервисов и маршалит их в UI-поток (`Dispatcher.BeginInvoke`). `RuleItemVm` переиспользует объекты при обновлении счётчиков, чтобы не пересоздавать карточки каждую секунду.
- `TrayService` использует WinForms `NotifyIcon` + `ContextMenuStrip` с тёмной палитрой; tooltip показывает скорость, меню — активные сети и переключатель движка.
- `SingleInstance`: именованный mutex + событие активации. Elevated-перезапуск передаёт `--elevated`, и новый процесс ждёт освобождения mutex до 6 секунд, чтобы старый успел завершиться.
- `AppHost.RestartElevated` использует `Verb = "runas"`; при отмене UAC показывается сообщение.

## 4. Тестирование

Всего 51 юнит-тест (xUnit).

- `tests/NetEngine.Core.Tests` (xUnit): `RouteResolver` (все ветки Fallback/BypassVpn/недоступность), `ProcessMatcher` (wildcards, пути, приоритет, конфликты), `AdapterClassifier`, `ProbeTarget`, `ShimChannel` (layout, seqlock-чётность, heartbeat, строки), нормализация правил/настроек, `DefaultRouteSettings` и фильтр процессов catch-all.
- `EngineDefaultRouteTests` — тесты движка с поддельными `ProcessMonitor`, `ShimInjector`, списком адаптеров и проверкой пользователя: приоритет явного правила над catch-all, подключение только подходящих процессов, появление новых процессов, поведение при пропаже/возврате адаптера (Block/System/резерв), возврат в System при выключении функции, скрытие фоновых ошибок и видимость ошибок явных правил.
- `tests/NetEngine.E2E` (консоль): реально запускает `curl.exe` x64 и x86 с внедрённым shim и проверяет:
  - Bind к активному адаптеру: loopback работает, публичный HTTPS проходит;
  - Bind к реальному, но немаршрутизируемому адаптеру: публичный запрос падает, loopback работает (доказательство привязки);
  - Block: публичный запрос падает, loopback работает;
  - heartbeat fresh → stale (5.5 с без обновления): поведение меняется с Bind на System.
- Ручная проверка UI: создание правил через шаблоны, авто-подключение реальных Steam/qBittorrent, остановка/запуск движка, elevated-перезапуск.

## 5. Известные компромиссы и направления развития

- DLL-инъекция через `LoadLibrary` блокируется песочницами CEF и некоторыми EDR. Альтернатива — manual mapping (своя загрузка образа в память) или WFP-фильтры с перенаправлением в user-mode прокси/стек.
- `shim.dll` остаётся загруженным в процесс до его выхода. Это не мешает работе (после остановки движка хуки прозрачны), но блокирует файл на диске и требует перезапуска цели после обновления.
- DNS системный. Для per-app DNS потребуется локальный DNS-прокси и перехват `getaddrinfo`/DNS-запросов.
- Хук `WSAIoctl` покрывает `ConnectEx`; другие расширенные функции (`WSARecvMsg` и т.п.) не перехватываются, так как не инициируют исходящее соединение.
- `bypass_vpn` в shared memory пока информативный: фактическую защиту обеспечивают `fail_closed` и выбор маршрута в `RouteResolver`.
- Для полноценной публикации нужна подпись кода; без неё возможны предупреждения SmartScreen и эвристики антивирусов.
