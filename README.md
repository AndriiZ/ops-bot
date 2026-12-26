# ops-bot

Telegram-бот (.NET 10, webhook) для керування всіма власними сервісами на хості та **стандарт розгортання**, за яким ці сервіси живуть. Бот показує стан сервісів, розгортає нові версії з артефактів, відкочує на попередні, показує список змін до й після розгортання та причину помилки.

Один бот обслуговує всі сервіси хоста, розгорнуті за стандартом (§2). Сервіс підключається своїм `setup.sh`, перезапускати бота для цього не треба.

## 1. Як це працює

```
машина власника                       хост
───────────────                       ────────────────────────────────────────────────────────
build.sh ── артефакт ── scp ──▶ /opt/<id>/artifacts/<id>-<VERSION>.tar.gz (+ .sha256)
                                         │
Telegram ◀──▶ ops-bot (без root) ────────┤ читає: app, v*, artifacts, CHANGES.json, systemctl, health
                 │ пише запит            │
                 ▼                       ▼
        data/requests/<id>.req ──▶ ops-runner.path ─▶ ops-runner.sh (root) ─▶ /opt/<id>/bin/deploy.sh
                 ▲                                                               │
        data/results/<id>.{log,done} ◀──────────────────── вивід і код ──────────┘
```

- **Збірка** — `build.sh` проекту на машині власника: тести, `dotnet publish`, `VERSION`, `CHANGES.json`, архів і контрольна сума; `--upload HOST` копіює їх у `artifacts/` сервісу. На Windows те саме робить `build.ps1` (PowerShell 7.4+, Git for Windows): `-Rid`, `-SkipTests`, `-AllowDirty`, `-Upload HOST`.
- **Розгортання** — `deploy.sh` сервісу (root): розпаковує реліз у `v<VERSION>`, виконує підготовку проекту (наприклад, копію БД і міграції), перемикає `app`, робить смоктест і за потреби відкочується.
- **Бот** працює без прав root. На кнопку «Розгорнути» він лише пише файл запиту, а `ops-runner` (root, systemd `.path`) суворо перевіряє запит і запускає `deploy.sh`.

## 2. Стандарт сервісу

```
/opt/<id>/
├── app -> v1.0.0.845        активний реліз; systemd запускає сервіс через це посилання
├── v1.0.0.845/              релізи: активний і 2 попередні (KEEP_PREVIOUS)
├── v1.0.0.840/
├── v1.0.0.835/
├── data/                    спільні дані всіх релізів (пише лише сервіс)
├── configs/                 конфігурація: service.env, appsettings.Production.json, …
├── artifacts/               артефакти від build.sh --upload
└── bin/deploy.sh            оновлюється з кожного нового релізу (deploy/bin/*)
```

| Шлях | Власник і права | Хто що робить |
|---|---|---|
| `/opt/<id>`, `bin/` | `root:root 755` | — |
| `v<VERSION>/` | `root:<user>`, файли `644`, каталоги `755` | сервіс і бот лише читають; секретів у релізі немає |
| `configs/` | `root:<user> 755` | `service.env` — `644` (читає бот); секрети — `640` |
| `data/` | `<user>:<user> 750` | пише лише сервіс |
| `artifacts/` | власник, що завантажує (`SUDO_USER`) | `build.sh --upload` |

**`configs/service.env`** — параметри `deploy.sh` і бота ([приклад](template/service.env.example)). Це дані, а не скрипт: `KEY=VALUE` без лапок.

| Ключ | Значення |
|---|---|
| `TITLE` | Назва в боті |
| `UNIT` | Юніт systemd (без `.service`), за замовчуванням — id |
| `SERVICE_USER` | Системний користувач сервісу |
| `ENTRY` | Файл, який має бути в кожному релізі (виконуваний файл застосунку) |
| `HEALTH_URL` | Смоктест і моніторинг: відповідь 2xx |
| `VERSION_URL` | Необов'язково: відповідь містить `"version":"<VERSION>"` активного релізу |
| `HEALTH_TIMEOUT` | Секунд на смоктест (60) |
| `KEEP_PREVIOUS` | Скільки попередніх релізів лишати (2) |
| `CONFIG_LINKS` | Файли з `configs/`, які кожен реліз отримує посиланням |
| `GITHUB_REPO` | Необов'язково: `owner/repo` релізів сервісу на GitHub. З ним бот оновлює сервіс кнопкою «⬆️ Оновити»: завантажує реліз і розгортає його (§10). Для приватного репозиторію потрібен ще токен у `/opt/<id>/github-token` |

**Юніт systemd** — [приклад](template/app.service.example): `WorkingDirectory` і `ExecStart` через `/opt/<id>/app`, `ConditionPathExists` на виконуваний файл (до першого деплою сервіс не стартує), `ReadWritePaths=/opt/<id>/data`, решта файлової системи лише для читання.

**Спільні файли шаблону** копіюються в проект без змін: [`template/deploy.sh`](template/deploy.sh), [`template/setup-service.sh`](template/setup-service.sh), [`template/changes.sh`](template/changes.sh). Нова версія шаблону — нова копія в кожному проекті.

## 3. Артефакт і список змін

`<id>-<VERSION>.tar.gz` і `<id>-<VERSION>.tar.gz.sha256`. Усередині:

| Файл | Призначення |
|---|---|
| `VERSION` | Рядок 1 — версія, рядок 2 — коміт, рядок 3 — час збірки (UTC) |
| `CHANGES.json` | Список змін українською й англійською (нижче) |
| застосунок | Вихід `dotnet publish --self-contained` для `linux-x64` чи `linux-arm64` |
| `deploy/bin/*` | `deploy.sh` та інші скрипти для `/opt/<id>/bin` |
| `deploy/hooks/pre-switch` | Необов'язково: підготовка релізу перед перемиканням (копія БД, міграції) |

`VERSION` і `CHANGES.json` ідуть першими в архіві: бот читає їх, не розпаковуючи все.

**Версія** — `<Version з .csproj>.<кількість комітів>`, наприклад `1.0.0.845`. Остання частина — номер збірки: за ним бот вибирає зміни між двома версіями. `build.sh` відмовляється збирати з незакоміченими змінами (`--allow-dirty` — лише для перевірки): інакше одна версія означала б різний код.

**Список змін** генерує `template/changes.sh` з історії git (гілка по first-parent, до 100 комітів). Беруться лише коміти, що змінюють файли сервісу (`PATHS` у `build.sh`). Текст — з трейлерів повідомлення коміту:

```
Server runs under systemd with smoke test and rollback

Change-uk: Сервер працює під systemd зі смоктестом і відкатом
Change-en: The server runs under systemd with a smoke test and a rollback
Co-Authored-By: …
```

Коміт без трейлерів дає свій заголовок обома мовами; `Change-uk: -` приховує коміт. Кожна зміна має `build` — номер збірки коміту гілки, що приніс її (для merge — кількість комітів merge-коміту), тож зміни feature-гілки належать збірці, у якій їх злито.

## 4. Розгортання, смоктест і відкат

`sudo /opt/<id>/bin/deploy.sh <артефакт>`:

1. перевіряє контрольну суму, розпаковує в `.incoming.*`, перевіряє `VERSION` і `ENTRY`, перейменовує в `v<VERSION>` (версія має бути новішою за активну);
2. виставляє права, створює посилання на файли з `configs/`;
3. виконує `deploy/hooks/pre-switch` (помилка — реліз видаляється, сервіс не змінюється);
4. перемикає `app` (`ln -sfn` + `mv -T`, одним кроком) і перезапускає юніт;
5. **смоктест**: юніт активний, `HEALTH_URL` дає 2xx, `VERSION_URL` показує нову версію — до `HEALTH_TIMEOUT` секунд;
6. не пройшов — друкує журнал сервісу від моменту перемикання, повертає `app` на попередній реліз, видаляє невдалий;
7. пройшов — встановлює `deploy/bin/*` у `bin/`, лишає активний і 2 попередні релізи, видаляє старіші релізи та їхні артефакти.

`deploy.sh --rollback [VERSION]` — повернення на попередній (або вказаний) реліз зі смоктестом; якщо той не працює, `app` повертається назад. `deploy.sh --status` — релізи й активний.

Коди завершення: `0` — готово; `1` — помилка, сервіс не змінено; `2` — смоктест не пройдено, працює попередній реліз; `3` — не працює і відкат (або попереднього релізу немає, тоді сервіс зупинено). Для бота останній рядок виводу — `@result <код> <деталі>`, а журнал сервісу — між `@journal-begin` і `@journal-end`. Бот перекладає код у причину українською чи англійською:

| `@result` | Причина |
|---|---|
| `ok` | — |
| `locked`, `no-artifact`, `no-checksum`, `checksum`, `extract`, `not-a-release` | інший деплой, немає файлу, контрольна сума, пошкоджений архів, не той сервіс |
| `active`, `exists`, `not-newer` | версія вже активна / вже є / не новіша |
| `config-missing`, `hook-failed` | немає файлу конфігурації / не вдалася підготовка (копія БД, міграції) |
| `rolled-back`, `first-failed`, `both-failed`, `target-failed` | смоктест не пройдено (з деталями: юніт не активний, health не 2xx, інша версія) |
| `no-active`, `no-previous`, `no-release` | для відкату немає релізу |
| `rejected`, `timeout` | `ops-runner` відхилив запит / деплой довше 30 хвилин |
| `no-repo`, `download`, `no-artifacts` | оновлення з GitHub (`update`): у `service.env` немає `GITHUB_REPO` / не вдалося завантажити реліз (з деталями, наприклад HTTP 404: релізу немає або токен не має доступу) / немає каталогу `artifacts/` чи запису в нього |

**ops-runner** обробляє `data/requests/*.req` — один рядок `deploy <id> <VERSION>`, `rollback <id> <VERSION|->` чи `update <id> <VERSION|latest>`. Він відхиляє (код 126) застарілий запит (понад 15 хвилин), сервіс поза `configs/services`, неправильну версію, `deploy.sh`, який може змінити не лише root. Результат — `data/results/<id>.log` і `<id>.done`.

`update` завантажує артефакт релізу GitHub `v<VERSION>` (або останнього — `latest`) у `artifacts/` сервісу й одразу запускає `deploy.sh`, тож смоктест, відкат і коди завершення ті самі, що й для `deploy`. Файли `<id>-<VERSION>.tar.gz` і `.sha256` спершу йдуть у тимчасовий каталог, далі перевіряється контрольна сума, `.sha256` лишається останнім; якщо артефакт уже на хості, він не завантажується знову. Знайдену версію `ops-runner` пише рядком `@version <VERSION>`. Репозиторій береться не із запиту, а з `GITHUB_REPO` у `configs/service.env` сервісу (файл змінює лише root). Обмеження — 300 МБ; файли отримують власника `artifacts/`. Не вдалося завантажити — код `1`, сервіс не змінено.

**Приватний репозиторій:** fine-grained токен GitHub лише на читання цього репозиторію (Contents: Read-only) у файлі `/opt/<id>/github-token` (`600`, root). Файл записує `setup.sh` сервісу; його читає лише `ops-runner`, бот доступу не має. Є файл — `ops-runner` завантажує реліз через API GitHub (потрібен `jq`), немає — за публічними посиланнями.

## 5. Встановлення бота

1. Створити бота в @BotFather, зберегти токен.
2. Отримати файли встановлення на хості й виконати setup. Найпростіше — пакет `ops-bot-setup.tar.gz` з релізу GitHub (§10), без scp; на хості, від звичайного користувача:
   ```bash
   mkdir -p ops-bot-setup
   ```
   ```bash
   curl -fsSL https://github.com/AndriiZ/ops-bot/releases/latest/download/ops-bot-setup.tar.gz | tar -xz -C ops-bot-setup
   ```
   ```bash
   sudo bash ops-bot-setup/deploy/setup.sh
   ```
   Той самий результат дає копія з клона репозиторію на машині власника:
   ```bash
   scp -r deploy template HOST:ops-bot-setup/
   ```
   ```bash
   ssh -t HOST sudo bash ops-bot-setup/deploy/setup.sh
   ```
3. Заповнити `/opt/ops-bot/configs/appsettings.Production.json`: `Bot:Token`, `Bot:WebhookUrl` (публічна HTTPS-адреса), `Bot:AdminIds`. `WebhookSecret` setup генерує сам. Свій Telegram ID бот покаже на `/start`, поки ID немає в `AdminIds`. Якщо хост не бачить api.telegram.org, задати `Bot:Proxy` (`socks5://…`).
4. Реверс-проксі з TLS пропускає назовні лише `POST /telegram/webhook` на `127.0.0.1:8095`. Приклад для nginx (`/etc/nginx/sites-available/ops-bot`, потім `sudo ln -s` у `sites-enabled`, `sudo nginx -t && sudo systemctl reload nginx`). Telegram приймає webhook лише з валідним сертифікатом і лише на портах 443, 80, 88, 8443:
   ```nginx
   server {
       listen 443 ssl;
       http2 on;
       server_name ops.example.com;

       ssl_certificate     /etc/letsencrypt/live/ops.example.com/fullchain.pem;
       ssl_certificate_key /etc/letsencrypt/live/ops.example.com/privkey.pem;

       location = /telegram/webhook {
           limit_except POST { deny all; }
           proxy_pass http://127.0.0.1:8095;
           proxy_set_header Host $host;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
       }

       # Сповіщення GitHub про новий реліз (§10). Без GitHub:WebhookSecret застосунок відповідає 404.
       location = /github/webhook {
           limit_except POST { deny all; }
           client_max_body_size 1m;
           proxy_pass http://127.0.0.1:8095;
           proxy_set_header Host $host;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
       }

       location / {
           return 404;
       }
   }
   ```
5. Взяти артефакт — з релізу GitHub (§10) або зібрати самому.
   - З релізу GitHub: на хості, від користувача, який запускав setup (він власник `artifacts/`), без sudo:
     ```bash
     bash ops-bot-setup/deploy/fetch-release.sh
     ```
   - Зібрати на машині власника і завантажити:
     ```bash
     deploy/build.sh --upload HOST
     ```
     У PowerShell 7.4+ на Windows:
     ```powershell
     deploy/build.ps1 -Upload HOST
     ```
6. Перший деплой — вручну на хості (далі бот оновлює й себе):
   ```bash
   sudo /opt/ops-bot/bin/deploy.sh /opt/ops-bot/artifacts/ops-bot-<VERSION>.tar.gz
   ```

## 6. Підключення сервісу

1. Скопіювати в проект `template/deploy.sh`, `template/setup-service.sh`, `template/changes.sh`.
2. Додати `service.env`, юніт systemd, `build.sh` (за зразком [deploy/build.sh](deploy/build.sh)): `PATHS`, тести, `dotnet publish`, `VERSION`, `CHANGES.json`, `deploy/bin/deploy.sh`, за потреби `deploy/hooks/pre-switch`.
3. Сервіс віддає версію релізу на `VERSION_URL` (`"version":"1.0.0.845"`) — так смоктест бачить, що працює саме новий реліз.
4. `setup.sh` проекту викликає `setup-service.sh <id> <user> <unit> <service.env>` і готує свою конфігурацію; сервіс з'являється в боті.

Приклад — [finance-app/deploy/server](../finance-app/deploy/server/README.md).

## 7. Бот

- `/status` (чи `/start`) — усі сервіси: 🟢/🔴, активна версія, доступний новий артефакт.
- Картка сервісу: юніт (стан, час старту, перезапуски), health, версія, попередні релізи, новий артефакт; кнопки «🚀 Розгорнути», «⬆️ Останній реліз з GitHub» (якщо є `GITHUB_REPO`), «↩️ Відкотити», «📜 Журнал», «🔄 Оновити».
- **До** розгортання бот показує зміни між активною й новою версією, **до** відкату — зміни, які буде скасовано; дію треба підтвердити.
- **Після** — результат усім адміністраторам: що сталося, причина помилки з деталями, ті самі зміни («Зміни» / «Не розгорнуто» / «Скасовано»), журнал сервісу після невдалого старту.
- Моніторинг щохвилини: 🔴 після 3 невдалих перевірок поспіль, 🟢 після відновлення, 📦 новий артефакт зі списком змін і кнопкою розгортання.
- Мова — українська чи англійська: спершу з налаштувань Telegram, далі кнопка «🌐».
- **Меню** (кнопки під полем введення, за зразком tg-osbb): «📊 Стан сервісів», «📈 Статистика», «🌐 Перевірити проксі», «❓ Довідка» і «⋯ Інші команди» (там «🌐» — мова). Кнопку бот надсилає після `/start`, а також один раз після оновлення меню (`CommandMenu.Version`; версію кожного адміністратора зберігає `data/state/menu-versions.json`). Після зміни мови кнопки надсилаються знову, бо їхні написи залежать від мови. Синя кнопка «Меню» Telegram показує `/status`, `/proxy`, `/help`.
- `/stats` (кнопка «📈 Статистика») — аптайм **сервера** (`/proc/uptime`), аптайм **бота** (від старту процесу, з версією) і **вільне місце** на дисках: файлова система сервісів (`Ops:ServicesRoot`, `/opt`) і кореня `/`; якщо це одна й та сама файлова система, показується один рядок. Кнопка «🔄 Оновити» змінює те саме повідомлення. Бот читає лише `/proc/uptime` і статистику файлової системи, тож для цього не потрібні права root і не змінюється пісочниця systemd.
- `/proxy` (кнопка «🌐 Перевірити проксі») — перевірка доступності бота ззовні через проксі (нижче).
- 🆕 Сповіщення про новий реліз на GitHub (§10).
- 🟢/🔴 **Запуск і зупинка бота** (за зразком tg-osbb): при старті — версія і, якщо вона змінилась, попередня версія; при зупинці — версія й скільки бот працював. Файл `data/state/lifecycle` тримає позначку «running»; якщо вона лишилась від попереднього запуску, той запуск завершився без штатної зупинки (збій, `kill`, перезавантаження сервера), і повідомлення про старт каже про це з підказкою `journalctl -u ops-bot`. У циклі збоїв повідомлення про старт приходить не частіше ніж раз на 15 хвилин. Повідомлення про зупинку обмежене 5 секундами, тож не затримує зупинку сервісу. Вимикається `Bot:NotifyLifecycle: false`. Під час розгортання самого ops-bot адміністратор бачить 🔴 зупинку старої версії й 🟢 запуск нової з рядком «Попередня версія».

### Перевірка доступності ззовні через проксі

Telegram не повідомляє бота, що вебхук не працює (наприклад, nginx не запустився після перезавантаження хоста): бот сам звертається до Telegram і працює як завжди. Тому раз на 5 хвилин бот надсилає `POST` без секретного заголовка на свою публічну адресу (`Bot:WebhookUrl`) **через проксі на іншому сервері**. Відповідь `401` — увесь шлях працює (DNS, адреса, файрвол, nginx, застосунок). Після 2 невдалих перевірок поспіль адміністратори отримують 🚨, після відновлення — ✅. Без проксі перевірку вимкнено: запит з хоста на власну адресу не показує проблем ззовні.

```json
"Reachability": {
  "Enabled": true,
  "Url": null,
  "Proxy": "socks5://10.147.17.1:1080",
  "ProxyUsername": null,
  "ProxyPassword": null,
  "Proxies": [ { "Url": "socks5://10.147.17.2:1080", "Username": null, "Password": null } ]
}
```

- `Url` — адреса для перевірки; порожньо — `Bot:WebhookUrl`. `Proxy` — головний проксі (`socks5`, `socks4`, `http`, `https`), `Proxies` — резервні за порядком пріоритету.
- Перед кожною перевіркою бот перевіряє всі проксі (з'єднання й вхід SOCKS5). Збій проксі — не збій бота: перевірка йде через перший працюючий проксі; після 2 збоїв одного проксі за 3 години адміністратори отримують ⚠️; коли жоден проксі не працює, перевірку бота призупинено до відновлення проксі.
- `/proxy` показує результат для кожного проксі: з'єднання й вхід та запит до бота ззовні саме через цей проксі. Кнопка «🔄 Перевірити ще раз» повторює перевірку в тому самому повідомленні. Одночасно йде одна перевірка.
- Інтервал, час очікування й пороги — `Reachability:Interval`, `Timeout`, `FailuresBeforeAlert`, `RepeatAlertAfter`, `ProxyFailuresBeforeAlert`, `ProxyFailureWindow`.
- Бот працює без доступу до проксі, якщо `Reachability` не налаштовано: монітор просто вимкнено.

## 8. Безпека

- Бот працює від `ops-bot` без root: читає `/opt`, пише лише `/opt/ops-bot/data`. Розгортання виконує `ops-runner` (root) за файлом запиту, який перевіряє суворо; список сервісів (`configs/services`) належить root.
- Webhook перевіряє `X-Telegram-Bot-Api-Secret-Token`; назовні відкрито лише `POST /telegram/webhook` і `POST /github/webhook` (HMAC-SHA256 підпис `X-Hub-Signature-256`; без `GitHub:WebhookSecret` — 404). Керують лише `Bot:AdminIds` у приватному чаті.
- Секрети сервісів лише в `configs/` з правами `640`; релізи без секретів, читаються всіма (бот читає `CHANGES.json`).

## 9. Розробка

```bash
dotnet test
```

Тести `deploy.sh` і `ops-runner.sh` — на Linux (WSL) від root, лише в тимчасовому каталозі, systemctl замінено заглушкою:

```bash
sudo bash template/tests/deploy.test.sh
```

## 10. Збірка на GitHub

[`.github/workflows/build.yml`](.github/workflows/build.yml) запускається на кожен push у `master`, на pull request і вручну (`workflow_dispatch` з вибором `linux-x64` чи `linux-arm64`).

- `build` — `deploy/build.sh` (тести, `dotnet publish`, `VERSION`, `CHANGES.json`); артефакт зберігається як артефакт запуску на 30 днів.
- `deploy-scripts` — `template/tests/deploy.test.sh` від root.
- `release` — лише для push у `master`, після двох попередніх: реліз `v<VERSION>` з `ops-bot-<VERSION>.tar.gz`, `.sha256` і `ops-bot-setup.tar.gz`. Опис релізу — зміни після попереднього релізу з `CHANGES.json`, по рядку на зміну: `- 🇺🇦 <uk> 🇬🇧 <en>` (заголовок `Changes since v1.0.0.6:`). Бот читає цей формат ([ReleaseNotes.cs](src/OpsBot/Services/ReleaseNotes.cs)), тому не міняйте його в одному місці. Ручний запуск релізу не створює.

**`ops-bot-setup.tar.gz`** — пакет для першого встановлення на хості: `deploy/` (без `build.sh` і `build.ps1`) і `template/` (без `tests/`). Назва без версії, тому посилання `https://github.com/AndriiZ/ops-bot/releases/latest/download/ops-bot-setup.tar.gz` завжди веде на найновіший реліз. Розпакувати його в `ops-bot-setup/` і виконати `deploy/setup.sh` (§5, крок 2); пакет містить і `fetch-release.sh`.

### Як взяти збірку з GitHub

Репозиторій публічний, тому релізи завантажуються без токена. Артефакт має опинитися в `/opt/ops-bot/artifacts/`: спершу `.tar.gz`, потім `.sha256` (бот показує артефакт, лише коли є `.sha256`).

1. **Скрипт на хості** (рекомендовано) — [`deploy/fetch-release.sh`](deploy/fetch-release.sh). Запускати від власника `artifacts/`, не від root. Скрипт бере найновіший реліз (або вказану версію), звіряє контрольну суму й кладе файли в `artifacts/`:
   ```bash
   bash ops-bot-setup/deploy/fetch-release.sh
   ```
   ```bash
   bash ops-bot-setup/deploy/fetch-release.sh 1.0.0.4
   ```
   `OPS_REPO=owner/repo` задає інший репозиторій. Потім розгорнути з бота чи вручну (§5, крок 6). Для оновлення вже працюючого бота скрипт також підходить: нова версія з'являється в боті як 📦 і розгортається кнопкою.
2. **Вручну:** завантажити обидва файли зі сторінки релізу (Releases → `v<VERSION>` → Assets) і скопіювати на хост, `.sha256` останнім:
   ```bash
   scp ops-bot-<VERSION>.tar.gz HOST:/opt/ops-bot/artifacts/
   ```
   ```bash
   scp ops-bot-<VERSION>.tar.gz.sha256 HOST:/opt/ops-bot/artifacts/
   ```
3. **Приватний репозиторій:** скрипт не працюватиме без токена. Завантажити файли на машині власника (`gh release download v<VERSION> --repo owner/repo`) і скопіювати за п. 2.

Лише `.tar.gz` і `.sha256` з релізу потрібні боту. Збірка на машині власника (`build.sh`, `build.ps1`) лишається запасним шляхом, наприклад для `linux-arm64` чи перевірки до пушу.

### Сповіщення про нову збірку

Коли workflow публікує реліз, GitHub надсилає боту подію «Releases» (`POST /github/webhook`). Бот перевіряє підпис і кожному адміністратору його мовою пише 🆕 з назвою репозиторію, тегом, комітом і змінами після попереднього релізу. Один реліз сповіщається один раз (`data/state/announced-releases`). Якщо в `configs/service.env` сервісу є `GITHUB_REPO=owner/repo` цього репозиторію, а реліз новіший за активну версію, у повідомленні є кнопка **«⬆️ Оновити до <VERSION>»**. Зміни вже показано, тому натискання — підтвердження: бот пише запит `update <id> <VERSION>`, `ops-runner` (root) завантажує реліз і розгортає його, а адміністратори отримують звичайний результат розгортання. Те саме без сповіщення робить кнопка «⬆️ Останній реліз з GitHub» у картці сервісу (з підтвердженням). Без `GITHUB_REPO` кнопок немає: покладіть артефакт у `artifacts/` сервісу самі, і бот запропонує розгорнути (📦).

Налаштування (необов'язкове; без секрету кінцева точка відповідає 404):

1. Секрет: `deploy/setup.sh` генерує `GitHub:WebhookSecret` у новій конфігурації. У вже встановленій конфігурації додайте секцію `GitHub` самі (секрет — не коротший за 32 символи):
   ```bash
   openssl rand -hex 32
   ```
   ```json
   "GitHub": { "WebhookSecret": "<секрет>", "Repository": "AndriiZ/ops-bot" }
   ```
   `Repository` (`owner/repo`) — події інших репозиторіїв ігноруються, крім `GITHUB_REPO` підключених сервісів; порожньо — приймаються всі. Потім `sudo systemctl restart ops-bot`.
2. nginx пропускає `POST /github/webhook` (приклад — §5, крок 4).
3. У кожному репозиторії GitHub, про релізи якого має знати бот: Settings → Webhooks → Add webhook. Payload URL `https://<домен бота>/github/webhook`, Content type `application/json`, Secret — той самий, «Let me select individual events» → лише **Releases**.
4. Перевірка: після додавання GitHub надсилає `ping` (бот відповідає 200); вкладка Recent Deliveries показує відповіді.
5. Кнопка «Оновити»: у `service.env` сервісу має бути `GITHUB_REPO`. Для нового встановлення `deploy/service.env` уже має його; у вже встановленому ops-bot додайте рядок (файл належить root):
   ```bash
   echo 'GITHUB_REPO=AndriiZ/ops-bot' | sudo tee -a /opt/ops-bot/configs/service.env
   ```
   Запит `update` розуміє `ops-runner.sh` цього релізу. Він потрапляє в `/opt/ops-bot/bin/` разом з розгортанням релізу, тож перший реліз із цією можливістю розгорніть звичайним способом (§5, крок 6, чи кнопкою).
