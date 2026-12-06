# OpenNexusApi

OpenNexusApi to backend modularnej platformy CRM w .NET 10. Projekt powstaje jako wspólny fundament dla kolejnych modułów biznesowych, rozwijanych również przez agentów AI na podstawie specyfikacji i konwencji repozytorium.

Obecna wersja zawiera platformę API, moduł klientów `Customers` i moduł `Directory` zarządzający firmami oraz dostępem użytkowników. Frontend i pozostałe moduły CRM są kolejnymi etapami rozwoju.

## Co jest już zrobione

### Fundament platformy

- **.NET 10 i ASP.NET Core Minimal API** z konfiguracją środowisk Development i Production.
- **Modularny monolit i Vertical Slice**: każdy moduł ma własną logikę, endpointy, kontrakty i konfigurację danych.
- **Automatyczne wykrywanie modułów** z bibliotek `OpenNexus.Modules.*.dll`, wspólny interfejs `IModule` i rejestr dostępny przez API.
- **EF Core i PostgreSQL**: własny DbContext, schemat bazy i migracje dla modułu.
- **JWT Bearer i uprawnienia z bazy** sprawdzane osobno dla odczytu, tworzenia, aktualizacji i usuwania danych. Token identyfikuje użytkownika i firmę, a aktualne prawa wynikają z aktywnego członkostwa oraz ról Directory.
- **Izolacja firm (multi-tenancy)**: tenant z podpisanego JWT, filtry odczytu EF Core, kontrola tenanta przy zapisie i zabezpieczenie UPDATE/DELETE przez `TenantId`.
- **Walidacja FluentValidation**, odpowiedzi błędów Problem Details oraz znaczniki czasu UTC.
- **Wewnętrzny Event Bus** z kontraktem `CustomerCreatedEvent` i przykładowym subskrybentem.
- **OpenAPI w Development** oraz endpointy liveness i readiness. Readiness sprawdza połączenie z bazą i oczekujące migracje.

### Moduł Customers

- Tworzenie klienta, pobieranie szczegółów, aktualizacja i usuwanie.
- Lista klientów z paginacją, filtrem statusu oraz wyszukiwaniem fragmentu nazwy lub adresu e-mail z uwzględnieniem wielkości liter.
- Pola: nazwa, e-mail, telefon i status `Lead`, `Active` lub `Inactive`.
- Dodatkowe dane `CustomFields` przechowywane jako JSONB.
- Uprawnienia `customers.read`, `customers.create`, `customers.update` i `customers.delete`.
- Pierwsza migracja tworząca schemat `customers`, tabelę i indeksy.
- Przykładowe żądania w [OpenNexusApi.http](api/src/Host/OpenNexusApi/OpenNexusApi.http).

### Moduł Directory & Access

- Firmy (tenanty), ich nazwy i stan aktywności, odrębne od kontrahentów CRM.
- Profile użytkowników identyfikowane przez parę `issuer` i `subject`; edycja własnej nazwy i e-maila przez `/api/me`.
- Członkostwa użytkowników w wielu firmach i lista wyłącznie własnych aktywnych firm.
- Role firmowe, przypisywanie członków do ról i katalog uprawnień zarejestrowanych przez moduły.
- Uprawnienia z bazy przy każdym żądaniu: zmiana roli, wyłączenie członkostwa lub firmy blokują kolejny dostęp również ze starym JWT.
- Tworzenie firmy przez jawnie skonfigurowanego administratora, z atomowym utworzeniem roli Owner i członkostwa właściciela.
- Ochrona systemowej roli i ostatniego aktywnego Owner, również przy równoległych operacjach. Zakaz nadawania szerszych praw niż własne oraz przypisywania ról innej firmy.
- Własny schemat `directory`, migracja EF Core i kontrola gotowości bazy.

API nie przechowuje haseł i nie wydaje JWT. Logowanie pozostaje u zewnętrznego dostawcy tożsamości; claimy `permission` i `role` w tokenie nie zastępują dostępu z bazy. Konfigurację pierwszego administratora i przykłady opisuje [instrukcja backendu](api/README.md); gotowe żądania są w [Directory.http](api/src/Host/OpenNexusApi/Directory.http).

### Lokalne środowisko Docker i Visual Studio

Docker Compose zawiera **PostgreSQL, Redis i RabbitMQ**, healthchecki oraz trwałe wolumeny. Profil `http` uruchamia te kontenery przed startem API i czeka na ich gotowość. Na Windows próbuje również uruchomić Docker Desktop, jeśli silnik nie odpowiada.

W Visual Studio otwórz [OpenNexusApi.slnx](api/OpenNexusApi.slnx), ustaw `OpenNexusApi` jako projekt startowy, wybierz profil **http** i naciśnij **F5**. Samo otwarcie solution nie uruchamia kontenerów. Profil **http (bez Dockera)** uruchamia tylko API.

| Usługa | Adres lokalny |
| --- | --- |
| API | `http://localhost:5080` |
| OpenAPI JSON w Development | `http://localhost:5080/openapi/v1.json` |
| PostgreSQL | `localhost:5433`, baza `opennexus` |
| Redis | `localhost:6379` |
| RabbitMQ AMQP | `localhost:5673` |
| Panel RabbitMQ | `http://localhost:15673` |

Porty zależności są publikowane wyłącznie na `127.0.0.1`. Zatrzymanie debugowania kończy API, a kontenery pozostają dostępne do następnego uruchomienia. Zatrzymasz je poleceniem `docker compose stop` wykonanym w katalogu `api`.

### Testy

Projekt zawiera testy **xUnit**, testy API przez `WebApplicationFactory` oraz integrację z prawdziwym PostgreSQL przez **Testcontainers**. Testy tworzą i usuwają własny kontener bazy.

Sprawdzane są CRUD, JSONB, walidacja, paginacja, podpis JWT, aktualne uprawnienia z bazy, odwołanie członkostwa i wyłączenie firmy, izolacja odczytów i zapisów, klucze obce między tenantami oraz zakaz eskalacji praw. Test współbieżności chroni ostatniego właściciela, a testy architektury analizują referencje projektów.

### Instrukcje dla agentów AI

Repozytorium zawiera [główne instrukcje AGENTS.md](AGENTS.md), [konwencje backendu i katalog skilli](api/AGENTS.md) oraz **13 skilli** w [.agents/skills](.agents/skills).

Skille obejmują przygotowanie specyfikacji, moduły, encje, CRUD, uprawnienia, subskrypcje zdarzeń, wyszukiwanie, workflow, integracje, strony, widgety, testy i review. Do nowych funkcjonalności przygotowano [szablon specyfikacji](api/specs/_template.md) z kryteriami akceptacji i planem weryfikacji.

## Struktura repozytorium

```text
OpenNexusApi/
  AGENTS.md
  .agents/skills/               # Instrukcje do konkretnych zadań agentów
  api/
    OpenNexusApi.slnx
    compose.yaml
    src/
      Host/OpenNexusApi/       # Host API i lokalny start infrastruktury
      Platform/                # Core, Persistence, Security, MultiTenancy, Events
      Modules/Customers/       # Referencyjny moduł CRM
      Modules/Directory/       # Firmy, profile, członkostwa, role i dostęp
    tests/OpenNexusApi.Tests/   # Testy API, persistence i architektury
    specs/                     # Specyfikacje i szablon funkcjonalności
```

Ustawienia kompilacji są wspólne w `api/Directory.Build.props`, wersje NuGet w `api/Directory.Packages.props`, a wersja SDK w `api/global.json`.

## Pierwsze uruchomienie

Wymagane są SDK .NET 10 zgodne z `api/global.json` oraz Docker Desktop z kontenerami Linux. Z głównego katalogu repozytorium wykonaj w PowerShell:

```powershell
cd api
docker compose up -d --wait
dotnet restore
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project src/Modules/Directory --startup-project src/Host/OpenNexusApi --context DirectoryDbContext
dotnet ef database update --project src/Modules/Customers --startup-project src/Host/OpenNexusApi --context CustomersDbContext
dotnet run --project src/Host/OpenNexusApi --launch-profile http
```

Migracje są stosowane jawnie, poza startem hosta. Po przygotowaniu bazy kolejne uruchomienia wymagają tylko F5 lub polecenia `dotnet run` z profilem `http`.

Sprawdzenie startu: `/health/live`; gotowości bazy: `/health/ready`. Do pracy z klientami potrzebne są JWT, aktywna firma, członkostwo i odpowiednie role. Po pierwszej migracji skonfiguruj administratora i utwórz firmę według [instrukcji backendu](api/README.md). Sama obecność claimu permission w tokenie nie nadaje dostępu.

Kompilacja i testy, z katalogu `api`:

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

## Endpointy API

| Metoda | Ścieżka | Zastosowanie |
| --- | --- | --- |
| GET | `/health/live` | Sprawdzenie działania hosta |
| GET | `/health/ready` | Sprawdzenie bazy i migracji |
| GET | `/api/modules` | Lista zarejestrowanych modułów dla uwierzytelnionego użytkownika |
| GET / PUT | `/api/me` | Własny profil i stan dostępu / edycja profilu |
| GET / POST | `/api/tenants` | Lista własnych firm / utworzenie firmy przez administratora |
| GET / PUT | `/api/tenants/{id}` | Odczyt własnej firmy / zarządzanie jej nazwą i stanem |
| GET | `/api/permissions` | Katalog uprawnień dla zarządzającego rolami |
| GET / POST | `/api/roles` | Lista / utworzenie roli |
| GET / PUT / DELETE | `/api/roles/{id}` | Odczyt / edycja / usunięcie nieużywanej roli |
| GET / POST | `/api/memberships` | Lista / dodanie członkostwa |
| GET / PUT | `/api/memberships/{id}` | Odczyt / zmiana ról i stanu członkostwa |
| GET | `/api/customers` | Lista klientów bieżącej firmy |
| GET | `/api/customers/{id}` | Szczegóły klienta |
| POST | `/api/customers` | Utworzenie klienta |
| PUT | `/api/customers/{id}` | Aktualizacja klienta |
| DELETE | `/api/customers/{id}` | Usunięcie klienta |

## Kolejne etapy

- **Pozostałe moduły CRM**: Contacts, Activities, Sales oraz dalsze moduły biznesowe.
- **Frontend Angular** i wspólne komponenty formularzy, tabel oraz dashboardów.
- **Definicje Custom Fields** z konfiguracją, walidacją i uprawnieniami. Obecnie dostępny jest zapis dodatkowego obiektu JSONB.
- **Rozbudowa katalogu**: zaproszenia użytkowników, hierarchia organizacji w tenancie oraz konfiguracja docelowego dostawcy tożsamości. Profile, firmy, członkostwa i role są już dostępne w Directory.
- **Cache Redis i transport RabbitMQ z Transactional Outbox**. Kontenery są gotowe, a integracje aplikacyjne pozostają do implementacji. Obecny Event Bus działa w pamięci, bez trwałej dostawy i retry.
- **Rozszerzenia UI, wyszukiwarka i workflow**: widget injection, dynamiczne menu, OpenSearch/pgvector i silnik procesów.
- **Generatory i obserwowalność**: szablony `dotnet new crm-*`, OpenSpec, OpenTelemetry/Grafana, klient API NSwag i testy UI Playwright.

Szczegóły zakresu: [fundament platformy](api/specs/platform-foundation.md), [Directory & Access](api/specs/directory-access.md), [lokalna infrastruktura](api/specs/local-infrastructure.md) i [rozwój przez AI](api/specs/ai-development.md).
