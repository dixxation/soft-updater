# SoftUpdater


[![NuGet](https://img.shields.io/nuget/v/soft_updater_lib.svg)](https://www.nuget.org/packages/soft_updater_lib)
[![Latest release](https://img.shields.io/github/v/release/dixxation/soft-updater.svg)](https://github.com/dixxation/soft-updater/releases)

Система автообновления десктопного ПО через приватный GitLab.

Состоит из трёх частей:
- **soft-updater-api** — микросервис-прокси между клиентами и приватным GitLab
- **soft-updater-lib** — клиентская библиотека (.NET), встраивается в десктопное приложение
- **soft-updater-installer** — нативный инсталлер (Rust), зашит в библиотеку и выполняет саму замену файлов

---

## Архитектура

```
Десктоп (soft-updater-lib)
        │
        │  X-Api-Key
        ▼
soft-updater-api (публичный)
        │
        │  PRIVATE-TOKEN
        ▼
GitLab (приватный)
  └── releases
        ├── assets.links  ← билд (zip)
        └── description   ← changelog (markdown)
```

---

## soft-updater-api

Minimal API на ASP.NET Core 8. Хранит GitLab токен на своей стороне — клиенты его никогда не видят. Каждый клиент идентифицируется по `X-Api-Key`, который привязан к конкретному GitLab проекту.

### Панель управления

Откройте `/admin` по HTTPS и нажмите «Войти через Keycloak». Мастер-ключ больше
не даёт доступа к управлению. Без `Keycloak__Authority` панель закрыта, а клиенты
и мониторинг продолжают работать. При частичной настройке с заданным Authority
сервис проверяет обязательные параметры при запуске.

#### Настройка Keycloak

1. Создайте клиент OpenID Connect с включёнными **Client authentication** и **Standard flow**
   (Authorization Code с PKCE S256). Отключите Implicit flow и Direct access grants.
2. Для внешнего адреса `https://updater.example.org` задайте точные адреса
   **Valid redirect URIs** — `https://updater.example.org/auth/callback` и
   **Valid post logout redirect URIs** — `https://updater.example.org/auth/signed-out`.
3. Создайте роль клиента `updater-admin` и назначьте её администраторам. В выделенном
   client scope клиента добавьте mapper **User Client Role**. Укажите этот же Client ID,
   Token Claim Name `updater_roles`, тип String, включите Multivalued и Add to ID token.
   Оставьте префикс роли пустым. Роль только в access token не откроет панель.
4. Передайте сервису переменные окружения (Compose берёт их из окружения запуска).

| Переменная | Значение |
|---|---|
| `Keycloak__Authority` | `https://sso.example.org/realms/company` |
| `Keycloak__PublicOrigin` | `https://updater.example.org` без пути |
| `Keycloak__AllowHttp` | По умолчанию `false`. Значение `true` разрешает HTTP для адреса панели. Сам Keycloak всегда требует HTTPS. |
| `Keycloak__ClientId` | ID созданного клиента, например `soft-updater` |
| `Keycloak__ClientSecret` | Секрет клиента из хранилища секретов |
| `Keycloak__TrustedProxy` | При завершении TLS на прокси укажите его IP со стороны API. Прокси должен перезаписывать `X-Forwarded-Proto` значением `https` |

Сеанс в защищённой HttpOnly cookie действует до часа без продления.
Изменение ролей учитывается при следующем входе. «Выйти» закрывает локальный
сеанс и перенаправляет в Keycloak, где может потребоваться подтверждение выхода.
Для проверки войдите сначала без роли (ожидается отказ), затем с ролью
(откроется список проектов).

#### HTTP для тестовой сети

В изолированной сети можно задать в `.env` рядом с `compose.yaml`

```dotenv
Keycloak__AllowHttp=true
Keycloak__PublicOrigin=http://192.0.2.10:5444
```

Замените адрес на свой. Зарегистрируйте в Keycloak те же адреса входа и выхода с этой схемой,
хостом и портом (`/auth/callback` и `/auth/signed-out`). Открывайте панель по этому же адресу
с путём `/admin`. При HTTP сессионная cookie передаётся без шифрования. Для постоянной работы
используйте HTTPS. При HTTPS флаг не меняет защиту cookies.

#### Работа с пакетами

1. Нажмите «Добавить проект», найдите проект GitLab по названию или группе,
   выберите его из списка и укажите имя первого пакета. Можно также ввести число и выбрать «Использовать ID».
   Проект должен быть доступен сервису. Панель не создаёт репозитории и не загружает файлы в GitLab.
2. Задайте маску, например `*-win-x64.zip`. Проверьте выбор ссылки на последних 20 релизах.
   Предпросмотр показывает файлы без сравнения версий клиента.
3. Сохраните пакет и скопируйте выданный ключ в клиент. Ключ показывается один раз,
   на диске хранится только его SHA-256. Для других сборок нажмите «+ Пакет».
4. Отключение пакета блокирует доступ его ключа к API. Удаление отзывает выданный ключ.
   После удаления последнего пакета проект исчезает из списка.

В боковой панели поиск работает по подключённым проектам и пакетам. Названия с группой
загружаются из GitLab при входе. Если GitLab недоступен, остаётся ID проекта.
Все запросы к `/api/admin/*` требуют сеанса с ролью `updater-admin`. Для POST, PUT
и DELETE панель передаёт в `X-CSRF-Token` токен из `GET /auth/session`.
Токен GitLab остаётся на сервере.

Пакеты из `Auth:Keys` можно отключать, переименовывать и менять их маски.
Ключи с одним ID проекта и одинаковой исходной маской управляются вместе.
«Сбросить настройки» возвращает исходную маску и включает пакет.
Исходная конфигурация не перезаписывается. Как и прежде, при запуске требуется
хотя бы одна запись в `Auth:Keys`.

Каталог рассчитан на один экземпляр API. Данные хранятся в `data/packages.json`
относительно корня сервиса (в Compose используется том `updater-catalog`).
Для другого пути задайте `Catalog__Directory` вне `wwwroot` и обеспечьте доступ на запись.
При резервном копировании сохраняйте каталог вместе с конфигурацией.

### Эндпоинты

| Метод | URL | Описание |
|---|---|---|
| `GET` | `/api/updates/latest?currentVersion=1.2.3` | Последний релиз. `204` — версия актуальна |
| `GET` | `/api/updates/changelog?from=1.2.3` | Все релизы новее указанной версии |
| `GET` | `/api/updates/versions?page=1&pageSize=10` | Список версий. Размер страницы от 1 до 50 |
| `GET` | `/api/updates/download/{version}` | Скачать zip-архив релиза |
| `GET` | `/api/apps` | Статус всех приложений *(только master key)* |
| `GET` | `/api/health` | Доступность сервиса и GitLab |

### Аутентификация

Для `/api/updates/*` и `/api/apps` используется заголовок `X-Api-Key`.

- **App key** — привязан к одному проекту, выдаётся на каждое приложение и зашивается в его сборку
- **Master key** — видит все проекты, используется для отладки и мониторинга

### Конфигурация

```json
{
  "GitLab": {
    "ApiUrl": "https://your-gitlab.com/api/v4",
    "Token": "",
    "IgnoreSslErrors": false
  },
  "Auth": {
    "MasterKey": "",
    "Keys": {
      "ключ-приложения": 123,
      "ключ-варианта":  { "projectId": 123, "asset": "*-main.zip" },
      "ключ-варианта-2": { "projectId": 123, "asset": "*-lite.zip" }
    }
  }
}
```

Значение ключа — либо id проекта, либо объект `{ projectId, asset }`.

Секреты через переменные окружения:

```bash
GitLab__Token=glpat-xxx
Auth__MasterKey=my-master-secret
Auth__Keys__my-app-key=123
Auth__Keys__my-app-lite__projectId=123
Auth__Keys__my-app-lite__asset=*-lite.zip
```

### Несколько сборок одной версии

Если из проекта выходит несколько сборок одной версии — варианты продукта, платформы, —
все они лежат ассетами в одном релизе. Без маски сервис берёт **первую** ссылку релиза,
а её порядок задаёт GitLab, а не имя файла: клиент получил бы произвольную из них.

Маска `asset` привязывает файл к ключу:

| Ключ | projectId | asset | Что приедет клиенту |
|---|---|---|---|
| `my-app` | 123 | `*-main.zip` | `rc1.2.3-main.zip` |
| `my-app-lite` | 123 | `*-lite.zip` | `rc1.2.3-lite.zip` |

Поддерживаются `*` и `?`, регистр не важен. Маска без подстановочных знаков означает
«имя содержит»: `factoryOnly` эквивалентно `*factoryOnly*`. Сначала маска примеряется к
имени ссылки, затем — к имени файла в URL.

Что меняется, когда маска задана:

- `/latest` и `/versions` показывают только те релизы, в которых есть файл этого приложения;
- `/download/{version}` отдаёт **404**, если в релизе нет подходящего файла. Отдать
  «что-нибудь» нельзя: на машину приехала бы чужая сборка.

В `/versions` маска применяется к каждой странице GitLab отдельно. Даже если список
пуст, при `hasMore: true` запрашивайте следующую страницу с тем же `pageSize`.

Ключ без маски работает как раньше — первая ссылка релиза.

### Запуск

```bash
dotnet run --project soft-updater-api
# Scalar UI: http://localhost:5000/
```

```bash
GITLAB_TOKEN=glpat-xxx MASTER_KEY=secret docker compose up -d
```

---

## soft-updater-lib

Клиентская библиотека для встраивания в десктопное приложение. Проверяет
обновления, качает архив и changelog, и запускает нативный инсталлер.

### Пайплайн обновления

```
1. Запуск приложения
   └── StartAsync()  → разовая проверка + фоновый цикл
         ├── 204 → тихо, ничего не делать
         └── 200 → событие UpdateAvailable (показать пользователю диалог)

2. Фоновая проверка каждые CheckInterval (по умолчанию 5 минут)

3. Пользователь согласился → ApplyUpdateAsync(update)
   ├── Параллельно:
   │     ├── [A] Скачивание архива релиза   GET /api/updates/download/{version}
   │     └── [B] Сборка changelog            GET /api/updates/changelog?from={version}
   │               → пишется releaseNotes.md рядом с exe
   │
   └── После завершения [A]:
         └── Запуск нативного инсталлера (soft-updater-installer),
             после чего приложение завершает само себя.
```

### Механизм установки (soft-updater-installer)

Библиотека достаёт зашитый в неё нативный бинарь, кладёт рядом с exe и
запускает его, передавая аргументы. Сразу после запуска инсталлера
**приложение завершает себя** — пока оно живо, его файлы залочены и
заменить их нельзя (особенно на Windows).

Инсталлер — отдельный процесс. Он:
1. ждёт завершения хост-процесса по PID (или убивает его по таймауту);
2. распаковывает архив в целевую директорию — **корень-в-корень**
   (что в корне архива, то и в корне директории, без обёртки-папки);
3. удаляет временный архив;
4. перезапускает приложение.

Аргументы инсталлера:

```text
soft-updater-installer \
    --archive  <путь к скачанному zip> \
    --target   <директория установки> \
    --restart  <что запустить после обновления> \
    --wait-pid <PID хост-процесса> \
    --wait-timeout-secs <сколько ждать смерти хоста; по умолчанию 30>
```

### Инициализация

```csharp
var updater = new SoftUpdater(new UpdaterConfig
{
    ServiceUrl     = "https://updater.your-company.com",
    ApiKey         = "ключ-зашитый-в-сборку",
    CurrentVersion = "1.2.3",                 // или null — возьмётся из Assembly
    CheckInterval  = TimeSpan.FromMinutes(5),
});

updater.UpdateAvailable += async info =>
{
    // Показать пользователю — на усмотрение автора приложения.
    // info.Version, info.ChangelogMarkdown доступны здесь.
    await updater.ApplyUpdateAsync(info);     // когда пользователь согласился
};

updater.DownloadProgress += percent => { /* прогресс 0..100 */ };

await updater.StartAsync();
```

Также доступны `CheckOnceAsync()` — разовая проверка без фонового цикла,
и `GetVersionsAsync(page, pageSize)` — список версий с пагинацией.

---

## Тесты

### soft-updater-installer (Rust)

```bash
cd soft-updater-installer
cargo test
```

Покрыто:
- **распаковка** — файлы из корня и вложенных папок ложатся куда надо;
  существующий файл перезаписывается; вредный архив (`../`) отбивается;
- **ожидание процесса** — сам завершился / убит по таймауту;
- **сквозной прогон** — на настоящем бинаре: старый файл → архив с новым →
  мусорный процесс → инсталлер → файл заменён, архив удалён, рестарт сработал.

Тесты кроссплатформенные (Windows и Linux/Mac).

### soft-updater-api / soft-updater-lib (.NET)

```bash
dotnet test
```

---

## Сборка нативного инсталлера

Бинарь зашивается в библиотеку как EmbeddedResource. Пересобрать под обе
платформы:

```bash
cd soft-updater-installer
./build.sh        # кладёт win-x64 и linux-x64 в soft-updater-lib/Resources/
```

---

## Структура репозитория

```
/
├── soft-updater.sln
├── compose.yaml
│
├── soft-updater-api/            ← микросервис
│   ├── Endpoints/
│   │   ├── UpdatesEndpoints.cs
│   │   ├── AppsEndpoints.cs
│   │   └── HealthEndpoints.cs
│   ├── ApiKeyService.cs
│   ├── GitLabService.cs
│   ├── Model.cs
│   ├── Program.cs
│   ├── Dockerfile
│   └── appsettings.json
│
├── soft-updater-lib/            ← клиентская библиотека (.NET)
│   ├── Installer/InstallerRunner.cs
│   ├── Services/
│   │   ├── UpdaterClient.cs
│   │   └── ChangelogWriter.cs
│   ├── Models.cs
│   ├── SoftUpdater.cs
│   └── UpdaterConfig.cs
│
└── soft-updater-installer/      ← нативный инсталлер (Rust)
    ├── src/
    │   ├── main.rs              ← обёртка: разобрать аргументы → run
    │   ├── lib.rs
    │   ├── args.rs
    │   ├── extract.rs
    │   ├── wait.rs
    │   └── bin/test_helper.rs   ← пустышка для тестов
    ├── tests/
    ├── Cargo.toml
    └── build.sh
```

---

## Публикация Docker-образа API

При пуше тега вида `v0.2.0` workflow `Release` после успешной публикации NuGet
и GitHub Release отправляет образ в GitHub Container Registry (GHCR).
Стабильный релиз получает теги `0.2.0` и `latest`. Для `v0.2.0-rc.1` публикуется
только `0.2.0-rc.1`. Слияние PR само по себе публикацию не запускает.

```bash
docker pull ghcr.io/dixxation/soft-updater-api:0.2.0
```

Для публикации используется встроенный токен GitHub Actions с правом `packages: write`.
Для скачивания приватного образа нужен доступ на чтение пакета. В образ не входят
`appsettings.json` и локальный каталог пакетов. Передайте настройки GitLab, Auth
и Keycloak при запуске и подключите постоянный том к `/app/data`. API слушает
порт `5444`. Публикация образа не обновляет запущенные контейнеры.

## Как подготовить релиз в GitLab

1. Собрать билд, упаковать в zip — **сборка в корне архива** (exe лежит на верхнем уровне, без обёртки-папки)
2. Создать GitLab Release с тегом версии (например `2.4.7`)
3. Прикрепить zip как **release link** (`assets → links`) — именно он будет скачан клиентами
4. В описании релиза написать changelog в markdown — он уйдёт в `releaseNotes.md` на машине пользователя

> Исходники которые GitLab прикладывает автоматически (`assets → sources`) игнорируются — сервис берёт `link`: первый, либо подходящий под маску `asset` ключа.


# TODO

- Резолвить платформу на стороне клиента: сейчас вариант сборки выбирается маской в конфиге
  сервиса (по ключу приложения), а не параметром запроса от либы.
- Каналы обновлений (release / dev). Сейчас поддерживается только релизный поток: `IsNewer`
  разбирает тег через `Version.TryParse`, поэтому теги, из которых не читается `x.y.z`
  (`rc1.4.21`, `1.4.22-dev`), отбрасываются и `/latest` отвечает 204. Предрелизы до конечного
  пользователя не доезжают — сейчас это и требуется. Если появится dev-канал, понадобится
  и разбор таких тегов, и признак канала у ключа приложения.