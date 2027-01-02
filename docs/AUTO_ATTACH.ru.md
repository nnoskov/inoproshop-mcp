# Подключение к уже открытому InoProShop без единого клика

Флаг `--auto-attach` убирает ручной шаг **Tools → Scripting → Execute Script File** для IDE, которую пользователь открыл сам. MCP готовит тот же проверенный bootstrap-скрипт, что и в ручном режиме; небольшой C#-агент сам вызывает этот скрипт в целевом окне и ждёт, пока watcher опубликует корректный handshake.

Ручное подключение остаётся доступным и не меняется, если `--auto-attach` не включён. English version: [AUTO_ATTACH.md](AUTO_ATTACH.md).

## Архитектура

```
MCP (Node, stdio)
  │  готовит attachment.json + attach-watcher.py (прежний проверенный bootstrap)
  │  пишет <sessionDir>\auto-attach.request.json
  ▼
InoProShopAttachAgent.exe (с правами администратора, резидентный или одноразовый)
  │  сверяет запрос с attachment.json
  │  находит уже открытое окно InoProShop по exe + проекту
  │  активирует окно, открывает Tools → Scripting → Execute Script File…
  │  подставляет путь к подготовленному attach-watcher.py в диалог
  ▼
InoProShop (уже открыт; MCP его не запускает)
  └─ attach-watcher.py устанавливает watcher и публикует session.json/ready.signal
  ▲
  │  агент проверяет handshake и пишет auto-attach.result.json
MCP ждёт результат, подключается и, как раньше, сверяет путь проекта
```

Агент — **не плагин InoProShop** и не требует CODESYS Automation Platform SDK. Это внешний Windows-помощник, автоматизирующий штатный интерфейс.

## Требования

- Windows 10/11 с активным разблокированным рабочим столом. UI-автоматизация не работает в session 0, службах, на заблокированном экране и в headless RDP.
- Установленный InoProShop и точный Profile, настроенный в MCP.
- InoProShop запущен от администратора. На проверенной установке он всегда стартует с повышенными правами. Агент должен работать с тем же или более высоким уровнем целостности; иначе Windows UIPI блокирует ввод. При нехватке прав агент возвращает `elevation_required`, а не делает вид, что подключился.
- Для сборки из исходников нужен компилятор C# из .NET Framework 4.x (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), входящий в Windows 10/11. NuGet и отдельный .NET SDK не нужны. Собранный агент работает на .NET Framework 4.8, который есть в Windows.

## Сборка

```powershell
npm ci --ignore-scripts
npm run build          # TypeScript + Python-скрипты + dist/attach-agent/InoProShopAttachAgent.exe
# только агент:
npm run build:agent
npm run test:agent     # self-test exe
```

Исполняемый файл: `dist/attach-agent/InoProShopAttachAgent.exe`. Исходники — в [tools/InoProShopAttachAgent](../tools/InoProShopAttachAgent/).

## Включение zero-click

Добавьте `--auto-attach` в существующую конфигурацию attach-only; флаг `--attach-existing` обязателен:

```json
{
  "mcpServers": {
    "inoproshop": {
      "command": "node",
      "args": [
        "D:/path/to/inoproshop-mcp/dist/bin.js",
        "--codesys-path", "C:/path/to/InoProShop.exe",
        "--codesys-profile", "ВАШ_ТОЧНЫЙ_INOPROSHOP_PROFILE",
        "--workspace", "D:/PLC/Workspace",
        "--mode", "persistent",
        "--attach-existing",
        "--read-only",
        "--auto-attach"
      ]
    }
  }
}
```

Дополнительные параметры:

| Параметр | По умолчанию | Назначение |
|---|---|---|
| `--attach-agent <path>` | `dist/attach-agent/InoProShopAttachAgent.exe` | Исполняемый файл агента (или `.js`/`.cjs` тестовая заглушка) |
| `--attach-timeout <ms>` | `30000` | Время на запуск скрипта и ожидание handshake watcher; минимум 1000 мс |

Готовый пример: [config/mcp.auto-attach.example.json](../config/mcp.auto-attach.example.json).

### Права администратора: выберите один вариант

**A. Резидентный агент (рекомендуется, если MCP работает от обычного пользователя).** Один раз запустите агента от администратора и оставьте работать:

```powershell
Start-Process -FilePath "D:\path\to\inoproshop-mcp\dist\attach-agent\InoProShopAttachAgent.exe" `
  -Verb RunAs -ArgumentList @("run")
```

Агент пишет heartbeat в `%TEMP%\inoproshop-mcp-v1\auto-attach\agent.json`. MCP видит его и передаёт каждый запрос через резидентного агента: VS Code/DSH/MCP не нужно запускать от администратора, и UAC не появляется на каждое подключение. Для полностью автоматического запуска после перезагрузки агента можно добавить в планировщик задач с «Run with highest privileges».

**B. MCP от администратора.** Запустите VS Code/DSH/терминал от имени администратора. Резидентный агент не нужен: на каждый запрос MCP запускает `InoProShopAttachAgent.exe handle ...`, который наследует права администратора, вызывает меню, сообщает результат и завершается.

Если не выполнено ни одно условие, агент работает со средними правами, обнаруживает повышенные права целевой IDE и возвращает `elevation_required`. Ответ инструмента содержит ручной fallback — `scriptPath`; проект не открывается, не переключается и не сохраняется.

При нестандартном корне сессий передайте тот же `--session-root <dir>` резидентному агенту (или задайте `INOPROSHOP_MCP_SESSION_ROOT` и для MCP, и для окружения агента).

## Порядок работы

InoProShop уже открыт (с целевым проектом или пустой на Start Page), агент доступен:

1. Вызовите `connect_to_open_project` с `projectFilePath`.
2. Если watcher ещё не существует, MCP готовит проверенный attach-скрипт и пишет `auto-attach.request.json`.
3. Резидентный агент (или одноразовый агент, если MCP запущен от администратора) сверяет запрос с `attachment.json`, затем вызывает меню для подготовленного скрипта.
4. Агент ждёт появления корректных `session.json`/`ready.signal`; MCP подключается и проверяет путь основного проекта. При успехе тот же вызов `connect_to_open_project` возвращает `state: "connected", verified: true` — без ручного выбора файла и без кликов.
5. Если InoProShop пуст, запрос нацелен на пустое главное окно (его заголовок совпадает с именем профиля). Attach-скрипт допускает пустую IDE, а `connect_to_open_project` открывает запрошенный проект через установленный watcher до итоговой проверки; ответ содержит `openedFromEmpty: true`. Другой уже открытый проект автоматически не переключается: используйте `switch_project` с `confirm=true`.
6. `prepare_existing_session` можно использовать отдельно: с `--auto-attach` он готовит bootstrap, запускает агента, возвращает `autoAttach`, а `attach_codesys` затем проверяет и подключает watcher.

Если auto-attach не удался, ответ имеет `state: "auto_attach_failed"` и ручной fallback: выполните возвращённый `scriptPath` в целевой IDE один раз, затем снова вызовите `connect_to_open_project` или `attach_codesys`. Подготовленное подключение не перезаписывается и не удаляется. Без `--auto-attach` сохраняется полностью ручной сценарий.

Агент на короткое время забирает фокус, чтобы воспользоваться меню. Не работайте с целевой IDE в момент запуска attach. Агент не запускает, не закрывает, не сохраняет и не переключает проект; если IDE пуста, MCP открывает запрошенный проект через установленный watcher после handshake.

## Что проверяет агент

До любых действий в интерфейсе агент проверяет:

- запрос относится к реальному каталогу `<sessionRoot>\<sessionId из 24 hex>`;
- `attachment.json` существует, содержит непустой token, а его `identity`, `projectFilePath`, `codesysPath` и `version` согласуются с запросом;
- `scriptPath` — ровно `<sessionDir>\attach-watcher.py` и это настоящий файл; произвольный путь к скрипту не принимается;
- запрос не истёк;
- исполняемый файл целевого процесса совпадает с `codesysPath`;
- заголовок целевого окна содержит имя запрошенного проекта (или полный путь). Если такого окна нет, как fallback принимается пустое главное окно InoProShop, заголовок которого совпадает с именем настроенного профиля. Если подходят несколько окон, выбирается foreground-окно, только когда выбор однозначен; иначе `target_ambiguous`;
- уровень целостности агента не ниже уровня целевого процесса (иначе `elevation_required`);
- у целевого процесса нет уже открытого модального диалога (`target_busy`).

После нажатия Open успех фиксируется только тогда, когда `session.json` и `ready.signal` согласуются с подготовленным `attachment.json` (identity, token, version, живой PID). Сам attach-скрипт по-прежнему проверяет процесс и требует либо отсутствие основного проекта (пустая IDE), либо совпадение с запрошенным проектом; дубликат watcher отклоняется.

Автоматизация проверена на **InoProShop 1.10.0.3 / CODESYS 3.5 SP11, английский UI**. Последовательность меню (Alt+T → Down ×5 → Right → Enter) зависит от порядка пунктов Tools в InoProShop. На другой OEM-версии или при изменённом меню последовательность может потребовать обновления; ручной сценарий остаётся fallback. Диалог выбора файла ищется по ID стандартных контролов Windows (Edit 1148, кнопка Open 1), а не по локализованному заголовку.

## Файлы и коды результата

Файлы в каталоге существующей сессии:

- `auto-attach.request.json` — пишет MCP после подготовки attachment; агент удаляет после обработки.
- `auto-attach.claimed` — короткоживущий claim-файл против повторной обработки.
- `auto-attach.result.json` — структурированный результат агента. MCP ждёт результат с тем же request id; устаревшие результаты игнорируются.

Heartbeat и журнал агента:

- `<sessionRoot>\auto-attach\agent.json` — heartbeat резидента (pid, version, protocol, sessionRoot, elevated, метки времени).
- `<sessionRoot>\auto-attach\agent.log` — диагностика (best effort); токены и содержимое скриптов не пишутся.

Коды результата:

| Код | Значение |
|---|---|
| `attached` | Handshake watcher проверен; можно подключаться |
| `elevation_required` | Целевой InoProShop имеет более высокий уровень целостности, чем агент |
| `target_not_found` / `target_ambiguous` | Подходящее окно не найдено или найдено несколько |
| `target_busy` | У целевого процесса уже открыт модальный диалог |
| `foreground_failed` | Не удалось безопасно вывести целевое окно на передний план |
| `dialog_not_found` / `dialog_submit_failed` | Диалог Execute Script File не открылся или не принял файл |
| `script_failed` / `timeout` | Скрипт не опубликовал корректный handshake вовремя |
| `invalid_request` | Проверка подготовленной сессии не прошла; UI не трогали |
| `non_interactive` | Агент запущен не в интерактивном рабочем столе |
| Коды MCP: `agent_not_configured`, `agent_not_found`, `agent_busy`, `agent_spawn_failed`, `agent_exited`, `agent_timeout`, `agent_invalid_result`, `agent_error`, `ready_not_observed` | Агент не настроен, не найден, занят, завершился, не ответил вовремя или сообщил успех без проверяемого handshake |

## CLI агента

```text
InoProShopAttachAgent.exe run [--session-root DIR] [--poll-ms N] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe handle [--session-root DIR] [--session-dir DIR] [--timeout MS] [--verbose]
InoProShopAttachAgent.exe status [--session-root DIR]
InoProShopAttachAgent.exe self-test
InoProShopAttachAgent.exe --version
```

- `run` (по умолчанию) — резидентный агент; один экземпляр на session root (именованный mutex).
- `handle` обрабатывает не более одного подготовленного запроса и завершается. MCP использует его, когда heartbeat резидента отсутствует.
- Если запроса нет, `handle` завершается с кодом 3 и не пишет результат.
- Агент никогда не повышает себе права и не вызывает UAC; права передаёт вызывающая сторона (резидент запущен администратором либо MCP запущен администратором).
- Резидентный агент использует deadline каждого запроса (MCP ставит его равным `--attach-timeout` + 5 с); явно переданный `run --timeout` ограничивает это ожидание сверху. Одноразовый `handle` по умолчанию ждёт 30 с и получает `--attach-timeout` от MCP.

## Проверенный сценарий (2026-12-27)

В среде разработки сквозной сценарий выполнен на живом **InoProShop 1.10.0.3 / CODESYS 3.5 SP11** с копией проекта Demo, открытой вручную:

- Запуск MCP из обычного процесса без агента с правами администратора дал `state: "auto_attach_failed"`, `code: "elevation_required"` примерно за 0,25 с; UI-ввод не отправлялся, ручной fallback остался доступен.
- С резидентным агентом, запущенным от администратора, `connect_to_open_project` с `--auto-attach` вернул `state: "connected"`, `verified: true`; агент сообщил `attached` примерно за 3,4 с (8,5 с на весь вызов MCP), включая открытие меню, отправку скрипта и проверку handshake watcher.
- Последующее чтение `get_all_pou_code` успешно выполнилось через подключённый watcher. Хэш и время изменения файла проекта после read-only сессии не изменились.
- Офлайн self-test C#-агента прошёл 169/169 проверок.

Так проверен режим резидентного агента с правами администратора. Одноразовый режим проверен автоматическими тестами на уровне аргументов/запуска, обработки ошибок, проверки готовности и сценария `elevation_required` для среднего уровня целостности; UI-автоматизация у обоих режимов общая.

## Ограничения и безопасность

- Это **UI-автоматизация**, а не поддерживаемый API CODESYS. Она зависит от проверенной версии и меню InoProShop; обновление вендора может её сломать. Это необязательное удобство, а не единственный способ подключения.
- Нужен интерактивный рабочий стол; агент на короткое время меняет foreground. Не используйте его из службы, фоновой сессии без доступа к рабочему столу или когда целевое окно занято пользователем.
- Агент не меняет `--read-only`, владение сессией, резервные копии и проверки prepare/attach. Он лишь запускает уже подготовленный проверенный скрипт; произвольное содержимое скрипта не принимается.
- `--auto-attach` включается явно и требует `--attach-existing`; поведение остальных режимов не меняется.
- В OEM-сборке без пункта Execute Script File или с изменённым меню используйте ручной сценарий. При ошибке подготовленное подключение остаётся валидным для ручного запуска.
