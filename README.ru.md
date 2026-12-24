<p align="center">
  <img src="src/decrypt_spm.Service/shared/res/icon.png" alt="Tizen SPM Kit" width="110" />
</p>

<h1 align="center">Tizen SPM Kit</h1>

<p align="center">
  <a href="README.md">English</a> ·
  <b>Русский</b>
</p>

<p align="center">
  <b>Диагностика, управление USB-накопителями и локальная работа с пакетами для телевизоров Samsung Smart TV (<a href="https://www.tizen.org/">Tizen OS</a> 4.0+).</b><br>
  Глубокая заводская телеметрия, управление USB из встроенного Web UI (<code>:8088</code>) и локальная обработка собственных пакетов <code>.spm</code> / <code>.tmg</code> через штатную <code>libappdrm</code> телевизора.
</p>

<p align="center">
  <img alt="Samsung TV" src="https://img.shields.io/badge/Samsung%20TV-Tizen%204.0%2B-00b4d8?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Toolkit" src="https://img.shields.io/badge/Toolkit-Diagnostics%20%2B%20USB%20%2B%20SPM-10b981?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Interface" src="https://img.shields.io/badge/Interface-TV%20UI%20%2B%20Web%20UI%20(:8088)-3b82f6?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Stack" src="https://img.shields.io/badge/Stack-C%23%20%2F%20Tizen.NET-8b5cf6?style=for-the-badge&amp;labelColor=1f2430">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/License-MIT-64748b?style=for-the-badge&amp;labelColor=1f2430"></a>
</p>

<p align="center">
  <a href="https://github.com/qwertykolea/Tizen-SPM-Kit/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/qwertykolea/Tizen-SPM-Kit?style=for-the-badge&amp;labelColor=1f2430&amp;label=Release&amp;color=3b82f6"></a>
  <a href="https://github.com/qwertykolea/Tizen-SPM-Kit/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/qwertykolea/Tizen-SPM-Kit/total?style=for-the-badge&amp;labelColor=1f2430&amp;label=Downloads&amp;color=2ea44f"></a>
  <a href="https://deepwiki.com/qwertykolea/Tizen-SPM-Kit"><img alt="Ask DeepWiki" src="https://img.shields.io/badge/DeepWiki-Ask%20AI-0891b2?style=for-the-badge&amp;labelColor=1f2430"></a>
  <a href="https://codewiki.google/github.com/qwertykolea/Tizen-SPM-Kit"><img alt="Google Code Wiki" src="https://img.shields.io/badge/Google%20Code%20Wiki-Docs-4285F4?style=for-the-badge&amp;labelColor=1f2430&amp;logo=google&amp;logoColor=white"></a>
  <a href="https://gitdiagram.com/qwertykolea/Tizen-SPM-Kit"><img alt="GitDiagram" src="https://img.shields.io/badge/GitDiagram-Architecture-0ea5e9?style=for-the-badge&amp;labelColor=1f2430"></a>
  <a href="https://explaingithub.com/qwertykolea/Tizen-SPM-Kit"><img alt="ExplainGitHub" src="https://img.shields.io/badge/ExplainGitHub-Explore-8b5cf6?style=for-the-badge&amp;labelColor=1f2430"></a>
</p>

<p align="center">
  <a href="#features"><b>Возможности</b></a> ·
  <a href="#screenshots">Скриншоты</a> ·
  <a href="#formats">Форматы</a> ·
  <a href="#installation">Установка</a> ·
  <a href="#remote">Пульт ТВ</a> ·
  <a href="#architecture">Архитектура</a> ·
  <a href="#rest-api">REST API</a> ·
  <a href="#security">Безопасность</a> ·
  <a href="#legal">Правовая информация</a> ·
  <a href="#troubleshooting">Проблемы</a>
</p>

> [!CAUTION]
> **Без авторизации — только для доверенной локальной сети!**
> Tizen SPM Kit запускает **HTTP-сервер (`:8088`) без аутентификации и шифрования** на всех сетевых интерфейсах ТВ, причём **автозапуск при включении ТВ включён по умолчанию**. Любой, у кого есть доступ к `<tv-ip>:8088`, может расшифровывать пакеты, читать/загружать/удалять файлы на подключённых USB-флешках, просматривать диагностику ТВ (`SN`, MAC) и останавливать службу. **Никогда не открывайте порт `8088` в интернет** — используйте изоляцию сети (VLAN), правила файрвола роутера, VPN или HTTPS reverse proxy с авторизацией. Подробнее см. раздел [Безопасность](#-безопасность).

---

<a id="features"></a>
## ✨ Основные возможности

- 🔍 **Глубокая диагностика и заводская телеметрия**: заводские параметры Samsung (`MN`, `PD`, `SN`, `FW`, `FC`, `MI`, `LS`, `MA`), физические HDMI и аудиоразъёмы по Device Tree, живые метрики CPU/RAM/Wi-Fi/Bluetooth, список приложений (SQLite), инспектор архивов (`/api/inspect`) и экспорт в `.json`/`.txt`.
- 🌐 **Встроенный Web UI (`http://<tv-ip>:8088`)**: сканирование дисков ТВ, режим **Show All Files** с живым фильтром, интерактивная **загрузка файлов и папок на USB** (`+ New Folder`), безопасное удаление файлов с USB, загрузка собственных пакетов и папок `userwidget/` с ПК по Drag & Drop, потоковые логи с подсветкой синтаксиса и фильтрацией по уровню/тексту (SSE + экспорт `.log`).
- 📺 **Единый экранный ТВ-интерфейс**: тёмная тема с QR-кодом, компактные `tabular-nums`-чипы CPU/RAM, плавные секундные часы, прогресс-бар, **Show All Files**, **Show Internal**, **Autostart: ON/OFF** и меню выхода (**Close Window** / **Stop Service & Exit**).
- 🔐 **Локальная обработка пакетов (`libappdrm`)**: для **законно приобретённых пакетов на вашем собственном ТВ** — обрабатывает `.spm`, `.tmg`, вложенные контейнеры `.zip` → `.tmg` и архивы `.zip` / `.wgt` прямо на устройстве штатной библиотекой `libappdrm` с независимыми переключателями **Output: .ZIP / .WGT** и отменой (**Cancel**). **Криптографические ключи не извлекаются и не распространяются.**
- 🛡️ **Надёжность фоновой службы**: объединяет `tizenspmkt.SpmService` и `tizenspmkt.SpmServiceUi` в одном `.wgt`-пакете; строгий контроль **Autostart: OFF** для холодных boot-запусков, кнопка **⏹ Stop** в Web UI, `Watchdog` (30 с), `OnLowMemory` GC, буферизованный `LogFile` (2 с) и баннер восстановления только при реальных падениях (`crashed`).

---

<a id="screenshots"></a>
## 🖼️ Скриншоты

<p align="center">
  <img src="docs/tv-ui.png" alt="Экранный ТВ-интерфейс Tizen SPM Kit" width="820" /><br>
  <sub><b>Экранный ТВ-интерфейс (1920×1080)</b></sub>
</p>

<details>
<summary>📸 Больше скриншотов (7)</summary>

<p align="center">
  <img src="docs/web-ui.png" alt="Web UI и менеджер USB-накопителей Tizen SPM Kit" width="820" /><br>
  <sub><b>Web UI и менеджер USB</b></sub>
</p>

<p align="center">
  <img src="docs/web-diagnostics.png" alt="Диагностика ТВ и заводская телеметрия Tizen SPM Kit" width="820" /><br>
  <sub><b>Диагностика и телеметрия ТВ</b></sub>
</p>

<p align="center">
  <img src="docs/web-diag-hardware.png" alt="Подключённые устройства и порты Tizen SPM Kit" width="820" /><br>
  <sub><b>Подключённые устройства и порты</b></sub>
</p>

<p align="center">
  <img src="docs/web-diag-apps.png" alt="Установленные приложения Tizen SPM Kit" width="820" /><br>
  <sub><b>Установленные приложения</b></sub>
</p>

<p align="center">
  <img src="docs/web-upload-modal.png" alt="Интерактивная загрузка файлов на USB Tizen SPM Kit" width="820" /><br>
  <sub><b>Загрузка файлов на USB</b></sub>
</p>

<p align="center">
  <img src="docs/web-inspect-modal.png" alt="Инспектор архивов Tizen SPM Kit" width="820" /><br>
  <sub><b>Инспектор архивов</b></sub>
</p>

<p align="center">
  <img src="docs/tv-ui-exit-modal.png" alt="Окно выхода ТВ-интерфейса Tizen SPM Kit" width="820" /><br>
  <sub><b>Меню выхода на ТВ</b></sub>
</p>

</details>

---

<a id="formats"></a>
## 📦 Поддерживаемые форматы

| Входной файл | Обработка | Результат |
|---|---|---|
| **`.tmg`** | Поиск `widget.license` (или встроенной лицензии), дешифровка `libappdrm`, распаковка и пересборка | `.zip` или `.wgt` |
| **`.spm`** (один или пакет) | Сопоставление с `.license`, дешифровка `libappdrm`, упаковка в архив с оригинальными именами | `.zip` или `.wgt` |
| **`.zip` → `.tmg` + `.license`** | Извлечение контейнера, сопоставление лицензии, аппаратная дешифровка и пересборка | `.zip` или `.wgt` |
| **`.zip` / `.wgt`** | Инспекция (`/api/inspect`), очистка лицензий или дешифровка шифрованных файлов внутри | `.zip` или `.wgt` |
| **`.license`** | Автопоиск по иерархии папок (`LicenseResolver`); прямое скачивание в Web UI | `.license` |

---

<a id="installation"></a>
## 🚀 Установка и релизы

| Способ | Кому подходит | Особенности |
|---|---|---|
| **Готовый `.wgt` из [Releases](../../releases/latest) (рекомендуется)** | Розничные ТВ (без SDK) | Скачайте `TizenSpmKit_v<версия>.wgt` и установите через **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** |
| **Сборка из исходников + [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** | Актуальный код из `main` | Соберите `scripts\build.ps1`, затем подпишите и установите через Samsung Account |
| **Свои `.p12` + `deploy-tv.ps1`** | Разработчикам со своими сертификатами | Сборка, подпись и установка по локальной сети через SDB (`:26101`) |

1. **Получите `TizenSpmKit_v<версия>.wgt`:** скачайте готовый пакет из [Releases](../../releases/latest) или соберите из исходников:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release
   ```
2. **Подпись и установка:** включите [Developer Mode](https://developer.samsung.com/smarttv/develop/getting-started/using-sdk/tv-device.html) на ТВ и установите `.wgt` через **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** (`Custom WGT`).
3. **Открытие Web UI:** перейдите на `http://<ip-телевизора>:8088` (точный адрес пишется в лог при старте и отображается в QR-коде на экране ТВ).

<details>
<summary>🔧 Дополнительно: подпись своими .p12 сертификатами и установка через SDB</summary>

Задайте `TIZEN_AUTHOR_P12`, `TIZEN_DIST_P12`, `TIZEN_CERT_PASS` (или передайте `-SignWithDefault` в `build.ps1` только для локальной отладки — тестовые сертификаты SDK не дают автозапуска на розничном ТВ):
```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release
powershell -ExecutionPolicy Bypass -File scripts\deploy-tv.ps1 192.168.1.100
```

</details>

---

<a id="remote"></a>
## 🎮 Управление с пульта Samsung Smart TV

| Кнопка | Действие |
|---|---|
| **D-Pad Вверх / Вниз** | Навигация по списку файлов или переключение между строкой кнопок и списком |
| **D-Pad Влево / Вправо** | Переключение кнопок действий или выбор накопителя |
| **OK / Enter** | Отметить / снять чекбокс пакета или нажать выбранную кнопку |
| **Красная** | Переключить выходной формат (`.ZIP` / `.WGT`) или отменить активную дешифровку |
| **Play / Pause / Зелёная** | Быстрый старт расшифровки отмеченных пакетов |
| **Жёлтая** | Выбрать все / Снять отметку со всех пакетов |
| **Синяя** | Показать / скрыть внутренние разделы (**Show Internal**) |
| **Return / Назад** | Открыть/закрыть окно выхода (**Close Window** / **Stop Service & Exit**) |

---

<a id="architecture"></a>
## 🏗️ Архитектура проекта

```text
spm/
├── src/
│   ├── decrypt_spm.Core/          # Кроссплатформенная библиотека (.NET Standard 2.0)
│   │   ├── Common/                # AppConstants, JsonWriter, JsonReader, LocalNetworkInfo, SafeExecutor
│   │   ├── Engine/                # DecryptionEngine, ArchiveDecryptionWorkflow
│   │   ├── Models/                # StorageModels, DecryptionModels, TvInfoModel, TvSystemSettingsInfo
│   │   ├── Qr/                    # Генератор QR-кода в формате PNG на C#
│   │   ├── Server/                # TvHttpServer (*.Decryption, *.Diagnostics, *.Storage, *.Streaming), StorageAccessPolicy, WebUiContent, MultipartParser
│   │   ├── Services/              # AutostartService, Детекторы (SerialNumberResolver, TizenSqliteHelper), LicenseResolver, ZipArchiveService, StorageScannerService
│   │   └── Web/                   # Модульный веб-интерфейс (index.html, app.css, js/*.js)
│   │
│   └── decrypt_spm.Service/       # Фоновая служба (Tizen.NET API4 ServiceApplication)
│       ├── shared/res/            # Иконка и ресурсы
│       ├── tizen-manifest.xml     # Манифест службы (on-boot и launch_on_event)
│       └── Program.cs             # Жизненный цикл, фильтр автозапуска, телеметрия и crash-логи
│
├── wgt/                           # Экранный ТВ-интерфейс внутри .wgt (res/wgt/)
│   ├── config.xml                 # Конфигурация виджета (автор: Tizen SPM Kit)
│   └── index.html                 # ES5 ТВ UI: будит службу, рисует QR и управляет расшифровкой
│
├── docs/                          # Обезличенные скриншоты для README
├── tests/
│   └── decrypt_spm.Tests/         # Модульные тесты xUnit (.NET 11)
│
├── scripts/
│   ├── build.ps1                  # Единый сборщик: XML-валидация, тесты и TizenSpmKit_v<версия>.wgt
│   ├── sign-wgt.proj              # MSBuild-подпись при наличии своих .p12 сертификатов
│   └── deploy-tv.ps1              # Установка WGT на ТВ через SDB
│
└── dist/
    └── TizenSpmKit_v<версия>.wgt   # Единый пакет .wgt (неподписанный по умолчанию)
```

Построено на базе [.NET](https://dotnet.microsoft.com/) и [Tizen.NET](https://github.com/Samsung/Tizen.NET).

---

<a id="rest-api"></a>
## 🔌 REST API и автоматизация

<details>
<summary>📡 Показать все HTTP-эндпоинты (:8088)</summary>

| Категория | Метод и путь | Назначение |
|---|---|---|
| **Web UI и служба** | `GET /`, `GET /app.css`, `GET /app.js` | Отдача Web UI HTML и сжатых gzip CSS/JS ассетов |
| | `GET /api/health` | Состояние службы, платформы, `libappdrm` и каталога данных |
| | `GET /api/status` | Версия, порт, `autostartEnabled`, `previousRun`, `recoveryDismissed` |
| | `GET / POST /api/autostart` | Чтение или переключение автозапуска (`{"enabled":true\|false}`) |
| | `POST /api/service/stop` | Отмена активной задачи и остановка фоновой службы *(в `curl` передавайте `-d "{}"`)* |
| | `POST /api/recovery/dismiss` | Скрытие баннера восстановления на текущую сессию *(в `curl` передавайте `-d "{}"`)* |
| | `GET /api/qr` | Генерация PNG QR-кода для `http://<tv-ip>:8088` |
| | `GET /api/metrics` | Текущая загрузка CPU % и RAM |
| **Дешифровка** | `POST /api/remote-decrypt` | Загрузка файлов из браузера, расшифровка и отдача `.zip`/`.wgt` |
| | `POST /api/decrypt-tv` | Расшифровка выбранных пакетов/архивов на накопителе ТВ (`format: zip\|wgt`) |
| | `POST /api/decrypt/cancel` | Отмена текущей операции дешифровки *(в `curl` передавайте `-d "{}"`)* |
| | `GET / POST /api/inspect` | Предпросмотр содержимого и манифестов архива до расшифровки |
| | `GET / DELETE /api/history` | Просмотр или очистка истории операций |
| **Диски и USB** | `GET /api/storages` | Список съёмных USB-флешек и внутренних разделов |
| | `GET /api/scan?path=...&all=1` | Сканирование пакетов, лицензий, архивов и прочих файлов (`otherFiles`, до 500) |
| | `GET /api/storage/download?path=...` | Скачивание пакета, архива или `.license` с диска ТВ |
| | `GET /api/storage/dirs?path=...&root=...` | Список подпапок USB и свободного места для загрузки |
| | `POST /api/storage/mkdir` | Создание новой подпапки на съёмном USB-накопителе |
| | `POST /api/storage/upload?path=...&overwrite=1` | Multipart-загрузка файлов и папок на съёмный USB-накопитель |
| | `POST / DELETE /api/storage/delete` | Безопасное удаление файла со съёмного USB-накопителя |
| **Телеметрия и логи** | `GET /api/tv-info` (`?summary=1`) | Полная или краткая аппаратная и заводская телеметрия JSON |
| | `GET /api/tv-info/export?format=json\|txt` | Экспорт отчёта диагностики в `.json` или `.txt` |
| | `POST /api/telemetry/serial` | Синхронизация серийного номера ТВ в кэш телеметрии |
| | `GET /api/logs` | Последние строки лога из памяти |
| | `GET /api/logs/previous` (`?raw=1`) | Лог предыдущего запуска (`previous.log`) |
| | `GET /api/logs/export` | Скачивание журнала текущей сессии в `.log` |
| | `GET /api/logs/stream` | Поток Server-Sent Events (SSE) для живых логов и прогресса |

</details>

<details>
<summary>⚡ Быстрые примеры curl (дешифровка с ПК, USB-цикл, телеметрия)</summary>

**1. Прямая расшифровка ПК → ТВ:**
```bash
curl -f -X POST "http://192.168.1.100:8088/api/remote-decrypt?format=zip" \
  -F "file=@app.tmg" \
  -F "file=@widget.license" \
  -o app_decrypted.zip
```

**2. Загрузка на USB → Дешифровка на ТВ → Скачивание:**
```bash
curl -f -X POST "http://192.168.1.100:8088/api/storage/upload?path=/opt/media/USBDriveA1/tizen&overwrite=1" \
  -F "file=@app.tmg" -F "file=@widget.license"

curl -f -X POST "http://192.168.1.100:8088/api/decrypt-tv" \
  -H "Content-Type: application/json" \
  -d '{"paths":["/opt/media/USBDriveA1/tizen/app.tmg"],"format":"zip"}'

curl -f "http://192.168.1.100:8088/api/storage/download?path=/opt/media/USBDriveA1/tizen/widget.license" -o widget.license
```

**3. Мониторинг / Home Assistant / Снимок телеметрии:**
```bash
curl -s "http://192.168.1.100:8088/api/health"
curl -s "http://192.168.1.100:8088/api/metrics"
curl -f "http://192.168.1.100:8088/api/tv-info/export?format=json" -o tv-diagnostics.json
```

</details>

---

<a id="security"></a>
## 🔒 Безопасность

> [!CAUTION]
> **Отсутствие авторизации и незашифрованный HTTP (`:8088`)**
> `TvHttpServer` привязывает `HttpListener` к `http://*:8088/` **без логина, пароля, API-токена и TLS**. Любое устройство, имеющее сетевой доступ к порту `8088` вашего ТВ, может расшифровывать пакеты, читать `.license` и файлы пакетов, загружать/создавать папки/удалять файлы на подключённых USB-накопителях, получать чувствительную телеметрию ТВ (`SN`, MAC, параметры Wi-Fi/сети, список приложений), переключать автозапуск и останавливать фоновую службу.

### 🚀 Автозапуск включён по умолчанию

> [!IMPORTANT]
> **По умолчанию автозапуск включён (`AutostartService` = `ON`):** если пакет подписан розничным сертификатом Samsung TV, фоновая служба стартует автоматически после загрузки ТВ и открывает порт `:8088` в локальной сети. Если вы пользуетесь инструментом от случая к случаю, переведите **Autostart: OFF** в ТВ UI или Web UI (и остановите текущую сессию через **⏹ Stop** или **Stop Service & Exit**).

### 🛡️ Встроенные механизмы защиты

- **Песочница записи и удаления только для USB (`StorageAccessPolicy`):** загрузка файлов, создание папок (`mkdir`) и удаление разрешены исключительно внутри точек монтирования съёмных USB-накопителей (`/opt/media/*`, `/media/*`, `/mnt/media_rw/*`, `/var/run/media/*`); внутренние разделы Tizen OS доступны только для чтения.
- **Защита от Path Traversal и симлинков:** пути проверяются по списку разрешённых корней, отклоняются `..`, UNC и корневые пути, выполняется разрешение Linux `realpath` на целевых каталогах и санитизация имён скачиваемых файлов.
- **CORS и фильтрация `Origin` для локальной сети:** браузерные кросс-доменные запросы (`POST`, `DELETE`, `PUT` и чувствительные `GET`-маршруты) с публичных сайтов блокируются — разрешены только приватные подсети RFC 1918, link-local, `localhost`/`.local` и loopback, а также выставляются заголовки `X-Frame-Options: DENY` и `X-Content-Type-Options: nosniff`. *(Важно: это защищает от вредоносных сайтов в браузере, но не ограничивает небраузерных клиентов вроде `curl` внутри той же LAN.)*
- **Ограничения ресурсов и защита от zip-бомб:** лимит 400 MB на multipart-загрузку, лимит 2 GB на суммарный объём распаковки с проверкой коэффициента сжатия, предварительная проверка свободного места на диске и блокировка параллельных тяжёлых операций.

### ✅ Рекомендации по защите сети

- **Никогда не пробрасывайте порт `:8088` в интернет** — не используйте Port Forwarding, DMZ или UPnP для ТВ.
- **Сегментация сети (VLAN / IoT-подсеть):** выделите ТВ в отдельный VLAN и разрешите TCP `8088` на уровне файрвола роутера только с доверенных рабочих станций.
- **Удалённый доступ:** используйте VPN-туннель (WireGuard / Tailscale) или HTTPS reverse proxy с авторизацией (Nginx / Caddy / Traefik с TLS + Auth) перед ТВ.
- **Отключайте автозапуск при простое:** держите **Autostart: OFF**, если не требуется постоянная доступность `:8088` в сети.
- **Очищайте отчёты перед публикацией:** экспортированные файлы диагностики `.json`/`.txt` содержат `SN` телевизора, MAC-адрес и сетевые параметры.

---

<a id="legal"></a>
## ⚖️ Правовая информация и отказ от ответственности

> [!IMPORTANT]
> **Целевое назначение — строго без пиратства**
> **Tizen SPM Kit** — независимый открытый инструмент для диагностики, управления USB-накопителями и инспекции пакетов, предназначенный **исключительно для исследований, обеспечения совместимости, резервного копирования и работы с законно приобретёнными пакетами и контентом на принадлежащих вам телевизорах Samsung Smart TV**.
>
> Авторы **прямо осуждают пиратство, нарушение авторских прав и несанкционированное распространение** сторонних приложений или защищённого контента. Используйте инструмент только с пакетами, на которые у вас есть законные права, и никогда не распространяйте расшифрованные сторонние пакеты.

- **Только локальное выполнение штатными средствами ТВ:** вся обработка выполняется локально на вашем телевизоре через встроенную системную библиотеку `libappdrm` с использованием локальных файлов лицензий самого устройства. Проект **не извлекает, не хранит, не взламывает и не распространяет криптографические ключи, сертификаты или чужое ПО** (в GitHub Releases публикуется исключительно `.wgt`-пакет самого тулкита).
- **Исключения DMCA §1201 и совместимость Smart TV:** в США Бюро по авторским правам (U.S. Copyright Office) периодически рассматривает исключения из **DMCA Section 1201**, касающиеся прошивок Smart TV, совместимости, исследований безопасности и законного доступа на устройствах, принадлежащих пользователю — см. официальный раздел [U.S. Copyright Office — Section 1201 Rulemaking](https://www.copyright.gov/1201/) и [Software Freedom Conservancy — DMCA Section 1201 Initial Submission (Smart TVs)](https://copyright.gov/1201/2014/petitions/Software_Freedom_Conservancy_1201_Initial_Submission_2014.pdf#1).
- **Отказ от ответственности (Disclaimer):** программное обеспечение предоставляется **«КАК ЕСТЬ» (AS IS)** без каких-либо гарантий по лицензии [MIT License](LICENSE). Авторы и контрибьюторы не несут ответственности за любое незаконное использование, повреждение оборудования или нарушение условий сторонних сервисов. Пользователь самостоятельно несёт ответственность за соблюдение применимого местного и международного законодательства.

---

<a id="troubleshooting"></a>
## 🛠️ Решение проблем

<details>
<summary>Автозапуск не срабатывает после включения ТВ</summary>

1. Розничные ТВ Samsung блокируют `on-boot` / `launch_on_event` для пакетов с тестовыми сертификатами SDK — подпишите `TizenSpmKit_v<версия>.wgt` сертификатом Samsung под DUID вашего ТВ (например, через **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)**).
2. Проверьте, что в ТВ UI или Web UI включён **Autostart: ON**, и подождите ~1 минуту после загрузки Smart Hub.

</details>

<details>
<summary>Как работает выключение автозагрузки (Autostart: OFF)</summary>

При **Autostart: OFF** любой холодный системный/boot-запуск фиксируется в `previous.log` (`[Autostart] Blocked cold boot launch`) и сразу завершается без открытия `:8088`. Ручной запуск **Tizen SPM Kit** из меню ТВ работает штатно. Остановить уже запущенную службу можно кнопкой **⏹ Stop** в Web UI или пунктом **Stop Service & Exit** на ТВ.

</details>

<details>
<summary>Не открывается Web UI с ПК или телефона</summary>

- Убедитесь, что ПК/телефон и ТВ находятся в одной локальной сети, ТВ включён и служба не остановлена вручную.
- При запросе доступа к локальной сети (**Local Network Access**) в Chromium нажмите «Разрешить».

</details>

<details>
<summary>Не отображается серийный номер (SN) после установки через Apps2Samsung</summary>

На Samsung Tizen 6.0+ сторонним приложениям внутри ТВ закрыт прямой доступ к серийному номеру `SN` (если он недоступен, строка `SN` просто скрывается). Чтобы один раз синхронизировать `SN` в `tv_serial.txt` на ТВ, выполните команду с любого ПК в той же сети, когда **телевизор включён (не в режиме ожидания / standby)**:

**PowerShell (Windows):**
```powershell
$tv = "192.168.1.100"
if ((Invoke-WebRequest "http://${tv}:9110/ip_control" -UseBasicParsing).Content -match '<serialNumber>([^<]+)</serialNumber>') {
  Invoke-RestMethod -Method Post "http://${tv}:8088/api/telemetry/serial" -Body $Matches[1].Trim()
}
```

**Bash (`curl`, Linux / macOS):**
```bash
TV="192.168.1.100"
SN=$(curl -fsS "http://$TV:9110/ip_control" | sed -n 's/.*<serialNumber>\([^<]*\)<\/serialNumber>.*/\1/p')
[ -n "$SN" ] && curl -fsS -X POST "http://$TV:8088/api/telemetry/serial" -d "$SN"
```

> Либо отправьте серийник вручную (из **Настройки → Поддержка → О данном телевизоре**, 8–32 буквы/цифры):
> `curl -fsS -X POST "http://192.168.1.100:8088/api/telemetry/serial" -d "0A1B2C3D4E5F6G7"`

</details>

<details>
<summary>Подключённая USB-флешка или внешний диск не отображаются в Web UI</summary>

На большинстве телевизоров Samsung Smart TV при переходе в **режим ожидания (standby / Instant On)** питание `5V` на USB-портах отключается либо Tizen автоматически размонтирует внешние тома (`/opt/media/USBDrive*`), даже если сам фоновый сервис на `:8088` остаётся доступен (поведение зависит от конкретной модели и порта, например выделенного порта `5V 1A HDD`). **Включите телевизор (экран активен)** и нажмите **Refresh Drives** в Web UI, чтобы смонтировать и увидеть USB-накопитель.

</details>

<details>
<summary>Почему загрузка, создание папок и удаление работают только на USB-флешках</summary>

`StorageAccessPolicy` ограничивает запись, создание папок и удаление только точками монтирования съёмных USB (`/opt/media/*`, `/media/*`, `/mnt/media_rw/*`, `/var/run/media/*`), чтобы исключить случайное изменение системных разделов Tizen OS.

</details>

---

## 📄 Лицензия

Проект распространяется под открытой лицензией [MIT License](LICENSE). Форки, копирование, модификации и контрибуция полностью приветствуются.
