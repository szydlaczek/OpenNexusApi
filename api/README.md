# OpenNexusApi

Fundament backendu CRM według dokumentu „Opis CRM w .NET.pdf”: .NET 10, ASP.NET Core Minimal API, modularny monolit, Vertical Slice, EF Core i PostgreSQL. Solution oraz host mają nazwę `OpenNexusApi`; biblioteki używają prefiksu `OpenNexus`.

## Co już działa

- Automatyczne wykrywanie bibliotek `OpenNexus.Modules.*.dll`, interfejs `IModule` i rejestr modułów.
- JWT Bearer oraz uprawnienia z ról w bazie: m.in. `customers.read`, `customers.create`, `customers.update`, `customers.delete`.
- Moduł `Directory`: firmy, profile identyfikowane przez issuer/subject, aktywne członkostwa, role, katalog uprawnień i ochrona ostatniego właściciela.
- Tenant z pojedynczego, poprawnego claimu `tenant_id` podpisanego JWT. Nagłówki HTTP i dane formularza nie wybierają firmy.
- Globalne filtry EF Core, kontrola tenantów przy zapisie i warunek współbieżności `TenantId` dla UPDATE/DELETE. Klucz alternatywny `(TenantId, Id)` przygotowuje relacje wewnątrz firmy.
- Moduł `Customers`: tworzenie, szczegóły, lista, aktualizacja, usuwanie, paginacja, filtr statusu oraz wyszukiwanie po nazwie/emailu z uwzględnieniem wielkości liter.
- FluentValidation, odpowiedzi Problem Details, znaczniki czasu UTC i JSONB `CustomFields`.
- Osobny `CustomersDbContext`, schemat `customers`, pierwsza migracja EF Core i kontrola gotowości bazy.
- Wewnętrzny Event Bus i kontrakt `CustomerCreatedEvent` z przykładowym subskrybentem logującym identyfikatory.
- OpenAPI w Development, plik `.http`, automatyczny start PostgreSQL/Redis/RabbitMQ z Docker Compose oraz testy xUnit/Testcontainers na PostgreSQL.

Platforma zawiera moduł biznesowy Customers oraz Directory & Access. Zakres katalogu dostępu opisuje [specyfikacja Directory](specs/directory-access.md), a kolejne etapy [specyfikacja fundamentu](specs/platform-foundation.md).

## Struktura

```text
api/
  OpenNexusApi.slnx
  src/
    Host/OpenNexusApi/
    Platform/
      OpenNexus.Platform.Core/
      OpenNexus.Platform.Persistence/
      OpenNexus.Platform.Security/
      OpenNexus.Platform.MultiTenancy/
      OpenNexus.Platform.Events/
    Modules/Customers/
      Contracts/
      Domain/
      Features/{CreateCustomer,GetCustomers,UpdateCustomer,DeleteCustomer}/
      Permissions/
      Persistence/Migrations/
      Subscribers/
    Modules/Directory/          # Profile, tenanty, role, członkostwa i ich migracje
  tests/OpenNexusApi.Tests/{Architecture,Infrastructure,Integration}/
  specs/
```

## Uruchomienie lokalne

Wymagania: SDK .NET 10 zgodne z `global.json` oraz zainstalowany Docker Desktop w trybie kontenerów Linux. Wszystkie poniższe polecenia wykonuj z katalogu `api` w PowerShell.

### Visual Studio: F5

Otwórz `OpenNexusApi.slnx`, ustaw projekt `OpenNexusApi` jako startowy, wybierz profil `http` i naciśnij **F5**. Profil włącza `LocalInfrastructure__Enabled=true`: przed startem API host uruchamia PostgreSQL, Redis i RabbitMQ przez `docker compose up --detach --wait`. Czeka na pozytywne healthchecki wszystkich trzech kontenerów; nieudany start zależności przerywa start API.

Na Windows, jeśli silnik nie odpowiada, host próbuje uruchomić Docker Desktop z domyślnego katalogu instalacji i czeka na niego do 3 minut. Pierwsze pobranie obrazów może zająć kilka minut. Samo otwarcie Visual Studio lub solution nie uruchamia kontenerów.

Profil `http (bez Dockera)` uruchamia samo API. Kompilacja, testy i zwykłe uruchomienie bez aktywnego profilu nie włączają mechanizmu. Mechanizm jest dostępny wyłącznie w Development. Testcontainers nadal zarządza własną bazą dla testów.

| Usługa | Adres lokalny | Konto deweloperskie |
| --- | --- | --- |
| PostgreSQL | `localhost:5433`, baza `opennexus` | `opennexus` / `opennexus_local_only` |
| Redis | `localhost:6379` | Bez hasła w lokalnym Compose |
| RabbitMQ AMQP | `localhost:5673` | `opennexus` / `opennexus_local_only` |
| RabbitMQ panel | `http://localhost:15673` | Jak wyżej |

Porty zależności są opublikowane wyłącznie na `127.0.0.1`. PostgreSQL używa portu hosta `5433`, a RabbitMQ portów `5673` i `15673`, aby współistnieć z innymi lokalnymi instalacjami na standardowych portach. Wszystkie trzy usługi mają trwałe wolumeny. Zatrzymanie debugowania kończy API, a kontenery pozostają dostępne przy kolejnym F5. Zatrzymasz je przez `docker compose stop`.

### Pierwsza migracja i terminal

Przy pierwszym uruchomieniu przygotuj schemat bazy poniższymi poleceniami. Po wykonaniu migracji kolejne uruchomienia wymagają tylko F5 lub ostatniego polecenia `dotnet run`.

```powershell
docker compose up -d --wait
dotnet restore
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project src/Modules/Directory --startup-project src/Host/OpenNexusApi --context DirectoryDbContext
dotnet ef database update --project src/Modules/Customers --startup-project src/Host/OpenNexusApi --context CustomersDbContext
dotnet run --project src/Host/OpenNexusApi --launch-profile http
```

API: `http://localhost:5080`; OpenAPI: `http://localhost:5080/openapi/v1.json`; liveness: `/health/live`; readiness: `/health/ready`. Readiness sprawdza połączenie z PostgreSQL i brak oczekujących migracji. Aplikacja nie wykonuje migracji automatycznie przy starcie.

Compose i `appsettings.Development.json` mają zgodne lokalne ustawienia PostgreSQL, Redis i RabbitMQ. Redis i RabbitMQ są przygotowanymi zależnościami infrastrukturalnymi; implementacja cache i transportu zdarzeń to kolejne etapy. Obecny Event Bus nadal działa w pamięci procesu.

Opcjonalnie skopiuj `.env.example` do `.env`, aby zmienić ustawienia kontenerów. Zmiany w `.env` nie konfigurują procesu .NET; uaktualnij również `ConnectionStrings__Postgres`, `ConnectionStrings__Redis` lub `RabbitMq__Host`, `RabbitMq__Port`, `RabbitMq__Username`, `RabbitMq__Password`, zależnie od zmiany. Connection string bazy możesz zapisać w user secrets:

```powershell
dotnet user-secrets set 'ConnectionStrings:Postgres' 'Host=localhost;Port=5433;Database=opennexus;Username=opennexus;Password=twoje-haslo' --project src/Host/OpenNexusApi
```

`docker compose stop` zatrzymuje zależności. `docker compose down` usuwa kontenery i sieć, zachowując dane w nazwanych wolumenach. Szczegóły automatycznego startu opisuje [specyfikacja infrastruktury](specs/local-infrastructure.md).

## Pierwszy administrator, lokalny JWT i pierwsza firma

Domyślnie nikt nie może tworzyć firm. Z katalogu `api` wskaż w user secrets parę issuer/subject pierwszego administratora i utwórz token deweloperski. Poniższe wartości odpowiadają `dotnet user-jwts --name developer`; przy zewnętrznym dostawcy użyj dokładnych `iss` i `sub` z jego tokenu.

```powershell
dotnet user-secrets set 'Directory:ProvisioningAdministrators:0:Issuer' 'dotnet-user-jwts' --project src/Host/OpenNexusApi
dotnet user-secrets set 'Directory:ProvisioningAdministrators:0:Subject' 'developer' --project src/Host/OpenNexusApi
dotnet user-jwts create --project src/Host/OpenNexusApi --name developer --audience http://localhost:5080 --valid-for 1h --claim 'tenant_id=11111111-1111-1111-1111-111111111111'
```

Narzędzie zapisuje konfigurację Bearer w ustawieniach Development, a klucz podpisu w user secrets. Uruchom ponownie API po tej konfiguracji. Nie dodawaj tokenów ani kluczy do repozytorium. Skopiuj token z wyniku do zmiennej poniżej lub do [Directory.http](src/Host/OpenNexusApi/Directory.http).

```powershell
$token = 'wklej-token'
$headers = @{ Authorization = "Bearer $token" }
Invoke-RestMethod 'http://localhost:5080/api/tenants' -Method Post -Headers $headers -ContentType 'application/json' -Body '{"id":"11111111-1111-1111-1111-111111111111","name":"Moja firma"}'
Invoke-RestMethod 'http://localhost:5080/api/me' -Headers $headers
Invoke-RestMethod 'http://localhost:5080/api/customers' -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"Acme Ltd","email":"office@acme.com","customFields":{"nip":"1234567890"}}'
Invoke-RestMethod 'http://localhost:5080/api/customers?page=1&pageSize=20' -Headers $headers
```

`POST /api/tenants` wykonuj raz dla danej firmy; ponowienie z tym samym ID zwróci 409. Utworzenie jest atomowe: powstają firma, profil twórcy, rola Owner i aktywne członkostwo. Opcjonalne ID pozwala zachować dostęp do klientów zapisanych wcześniej pod tym samym TenantId. Bez podanego ID serwer generuje nowe; kolejne tokeny muszą zawierać ten identyfikator.

Administrator wskazany w konfiguracji może tworzyć firmy i przywracać ich aktywność. Sama konfiguracja nie daje dostępu do danych firm, w których nie ma członkostwa. Systemowa rola Owner obejmuje wszystkie zarejestrowane uprawnienia w jednej firmie. Nie można jej zmienić/usunąć ani wyłączyć lub zdegradować ostatniego aktywnego Owner.

## Directory: użytkownicy, członkostwa i role

| Metoda | Endpoint | Dostęp |
| --- | --- | --- |
| GET / PUT | `/api/me` | Własny profil i bieżący stan dostępu; JWT z poprawnym issuer/subject |
| GET | `/api/tenants` i `/api/tenants/{id}` | Wyłącznie własne aktywne firmy, także bez aktywnego tenant_id w tokenie |
| POST | `/api/tenants` | Tożsamość z `Directory:ProvisioningAdministrators` |
| PUT | `/api/tenants/{id}` | `directory.tenants.manage` we własnej aktywnej firmie lub skonfigurowany provisioning administrator |
| GET | `/api/permissions` | `directory.roles.read` |
| GET | `/api/roles` i `/api/roles/{id}` | `directory.roles.read` |
| POST / PUT / DELETE | `/api/roles`, `/api/roles/{id}` | `directory.roles.manage` |
| GET | `/api/memberships` i `/api/memberships/{id}` | `directory.members.read` |
| POST / PUT | `/api/memberships`, `/api/memberships/{id}` | `directory.members.manage` |

Listy firm, ról i członkostw zwracają `PagedResult` i przyjmują `page` (od 1) oraz `pageSize` (1..100). Profile są globalne dla pary `(Issuer, Subject)`, natomiast role i członkostwa należą do konkretnej firmy. Użytkownik może mieć członkostwa w wielu firmach. Dodawanie członka wymaga dokładnego issuer i subject; e-mail nie jest używany do automatycznego łączenia kont.

Przykłady tworzenia roli i dodania członka są w [Directory.http](src/Host/OpenNexusApi/Directory.http). `PUT` członkostwa zastępuje jego zestaw `roleIds` i stan `isActive`. Nie można przypisać roli obcej firmy, nadać szerszych praw niż własne ani usunąć używanej roli. Tylko Owner może nadać innemu członkowi rolę Owner.

JWT służy do uwierzytelnienia i wyboru tenanta. **Claimy `permission` i `role` w tokenie nie nadają dostępu**: rozstrzyga aktualny stan firmy, członkostwa i ról w bazie. Odebranie członkostwa, zmiana uprawnień roli lub wyłączenie firmy obowiązuje od następnego żądania, również dla tego samego tokenu. Zlecone wcześniej, trwające operacje nie są retroaktywnie anulowane. Dane dostępu nie są cache'owane między żądaniami.

Zmiana aktywnej firmy wymaga tokenu dostawcy z innym podpisanym `tenant_id`; API nie wydaje własnych tokenów i nie akceptuje wyboru firmy przez nagłówek. Brak/niepoprawny JWT daje 401, brak aktualnego dostępu 403, a próba odczytu lub zmiany obcego rekordu 404. Konflikty, np. duplikat członkostwa lub usunięcie ostatniego Owner, dają 409.

Przy aktualizacji istniejącej instalacji zastosuj migrację Directory i skonfiguruj właściciela firmy. Dotychczasowy token zawierający tylko uprawnienia bez członkostwa przestaje wystarczać do pracy z Customers.

## Konfiguracja poza Development

Skonfiguruj zewnętrznego dostawcę tożsamości przez zmienne środowiskowe lub magazyn sekretów:

```text
ConnectionStrings__Postgres=Host=...;Database=...;Username=...;Password=...
Authentication__Schemes__Bearer__Authority=https://twoj-dostawca-tozsamosci
Authentication__Schemes__Bearer__Audience=opennexus-api
```

Host wymaga Authority przez HTTPS i Audience poza Development. Dostawca tożsamości odpowiada za logowanie oraz podpisane `iss`, `sub` i aktywny `tenant_id`. API zarządza profilami, firmami, członkostwami i rolami oraz sprawdza aktualny dostęp w bazie. Pierwszego administratora konfiguruj przez `Directory__ProvisioningAdministrators__0__Issuer` i `Directory__ProvisioningAdministrators__0__Subject` (kolejne osoby mają kolejne indeksy). Nie dodawaj rzeczywistych tożsamości administratorów do wersjonowanych ustawień. Publiczny ruch powinien korzystać z HTTPS; przy reverse proxy trzeba skonfigurować zaufane proxy i forwarded headers przed middleware HTTPS.

## Testy i kompilacja

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

Testy same tworzą i usuwają tymczasową bazę PostgreSQL przez Testcontainers oraz stosują migracje obu modułów; nie potrzebują uruchomionego Compose ani lokalnych danych. Weryfikują CRUD, JSONB, walidację JWT, bieżące uprawnienia z bazy, izolację odczytów i zapisów, odwołanie członkostwa, wyłączenie firmy, ochronę ostatniego Owner przy równoległych operacjach, zakaz eskalacji praw i klucze obce między tenantami. Testy architektury na tym etapie analizują referencje projektów.

Wersje pakietów znajdują się w `Directory.Packages.props`. Repozytorium używa Git SHA-1, zgodnego z Fork i mechanizmem SourceLink w SDK .NET 10; dodatkowe obejście konfiguracji Git nie jest potrzebne.

## Dodawanie modułu

Agenty AI korzystają z [AGENTS.md](AGENTS.md) i wskazanego tam katalogu 13 skilli w `../.agents/skills/`. Instrukcje obejmują specyfikacje, moduły, encje, CRUD, uprawnienia, zdarzenia, wyszukiwanie, workflow, integracje, strony, widgety, testy i review. Szczegóły procesu opisuje [specyfikacja rozwoju przez AI](specs/ai-development.md).

Przykładowe zlecenie: „Użyj crm-create-spec, aby opisać moduł Contacts w specs/contacts.md, z kryteriami izolacji tenantów i uprawnień”. Przy zleceniu implementacji modułu zastosuj `crm-create-module` oraz instrukcje właściwe dla jego funkcjonalności.

Szablon nowej specyfikacji: [specs/_template.md](specs/_template.md). Skille frontendu i przyszłych silników wskazują wymagane fundamenty; ich obecność nie oznacza gotowej implementacji tych obszarów.

1. Zapisz wymagania i kryteria akceptacji w `specs/`.
2. Utwórz bibliotekę `src/Modules/<Nazwa>/OpenNexus.Modules.<Nazwa>.csproj` i dodaj ją do solution oraz referencji hosta.
3. Zaimplementuj publiczny, bezparametrowy `IModule`; jego `Id` musi być unikalne. Host sam wykryje bibliotekę, bez zmian w `Program.cs`.
4. Dodaj własny DbContext, schemat bazy, migracje, uprawnienia przez `services.AddPermissions(...)`, endpointy Vertical Slice i testy izolacji tenantów. Owner automatycznie otrzymuje wszystkie uprawnienia z rejestru; zwykłym rolom przypisz nowe uprawnienia jawnie.
5. Publikuj kontrakty i zdarzenia w `Contracts/`. Nie odwołuj się do DbContext ani encji innego modułu. Dla komunikacji między modułami wydziel osobne biblioteki kontraktów.

Obecny Event Bus działa sekwencyjnie w pamięci, po zapisie klienta. Nie gwarantuje ponowienia ani atomowości zapisu i publikacji. Operacje biznesowe wymagające niezawodnej dostawy muszą najpierw otrzymać Transactional Outbox.
