# OpenNexusApi

Fundament backendu CRM według dokumentu „Opis CRM w .NET.pdf”: .NET 10, ASP.NET Core Minimal API, modularny monolit, Vertical Slice, EF Core i PostgreSQL. Solution oraz host mają nazwę `OpenNexusApi`; biblioteki używają prefiksu `OpenNexus`.

## Co już działa

- Automatyczne wykrywanie bibliotek `OpenNexus.Modules.*.dll`, interfejs `IModule` i rejestr modułów.
- JWT Bearer oraz osobne uprawnienia `customers.read`, `customers.create`, `customers.update`, `customers.delete`.
- Tenant z pojedynczego, poprawnego claimu `tenant_id` podpisanego JWT. Nagłówki HTTP i dane formularza nie wybierają firmy.
- Globalne filtry EF Core, kontrola tenantów przy zapisie i warunek współbieżności `TenantId` dla UPDATE/DELETE. Klucz alternatywny `(TenantId, Id)` przygotowuje relacje wewnątrz firmy.
- Moduł `Customers`: tworzenie, szczegóły, lista, aktualizacja, usuwanie, paginacja, filtr statusu oraz wyszukiwanie po nazwie/emailu z uwzględnieniem wielkości liter.
- FluentValidation, odpowiedzi Problem Details, znaczniki czasu UTC i JSONB `CustomFields`.
- Osobny `CustomersDbContext`, schemat `customers`, pierwsza migracja EF Core i kontrola gotowości bazy.
- Wewnętrzny Event Bus i kontrakt `CustomerCreatedEvent` z przykładowym subskrybentem logującym identyfikatory.
- OpenAPI w Development, plik `.http`, automatyczny start PostgreSQL/Redis/RabbitMQ z Docker Compose oraz testy xUnit/Testcontainers na PostgreSQL.

To inicjalizacja platformy z jednym działającym modułem referencyjnym. Zakres i kolejne etapy opisuje [specyfikacja](specs/platform-foundation.md).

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

## Lokalny JWT i pierwsze żądanie

W drugim terminalu, z katalogu `api`, utwórz token deweloperski. Narzędzie zapisuje konfigurację Bearer w pliku ustawień Development, a klucz podpisu w user secrets. Nie dodawaj tokenów ani kluczy do repozytorium. Po pierwszym utworzeniu tokenu uruchom ponownie API.

```powershell
dotnet user-jwts create --project src/Host/OpenNexusApi --name developer --audience http://localhost:5080 --valid-for 1h --claim 'tenant_id=11111111-1111-1111-1111-111111111111' --claim 'permission=customers.read' --claim 'permission=customers.create' --claim 'permission=customers.update' --claim 'permission=customers.delete'
```

Skopiuj token z wyniku do zmiennej poniżej lub do [OpenNexusApi.http](src/Host/OpenNexusApi/OpenNexusApi.http).

```powershell
$token = 'wklej-token'
$headers = @{ Authorization = "Bearer $token" }
Invoke-RestMethod 'http://localhost:5080/api/customers' -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"Acme Ltd","email":"office@acme.com","customFields":{"nip":"1234567890"}}'
Invoke-RestMethod 'http://localhost:5080/api/customers?page=1&pageSize=20' -Headers $headers
```

Token drugiej firmy musi mieć inny `tenant_id`. Dane utworzone pierwszym tokenem nie będą dla niego widoczne. Brak lub niepoprawny token daje 401, brak uprawnienia albo poprawnego tenanta daje 403, a próba dostępu do klienta innej firmy daje 404.

## Konfiguracja poza Development

Skonfiguruj zewnętrznego dostawcę tożsamości przez zmienne środowiskowe lub magazyn sekretów:

```text
ConnectionStrings__Postgres=Host=...;Database=...;Username=...;Password=...
Authentication__Schemes__Bearer__Authority=https://twoj-dostawca-tozsamosci
Authentication__Schemes__Bearer__Audience=opennexus-api
```

Host wymaga Authority przez HTTPS i Audience poza Development. Dostawca tożsamości odpowiada za logowanie, użytkowników, role, członkostwo w firmie oraz wydawanie podpisanych claimów `tenant_id` i `permission`. API weryfikuje token i uprawnienia. Lokalny katalog użytkowników, ról i tenantów nie jest jeszcze zaimplementowany. Publiczny ruch powinien korzystać z HTTPS; przy reverse proxy trzeba skonfigurować zaufane proxy i forwarded headers przed middleware HTTPS.

## Testy i kompilacja

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

Testy same tworzą i usuwają tymczasową bazę PostgreSQL przez Testcontainers; nie potrzebują uruchomionego Compose ani lokalnych danych. Weryfikują CRUD, JSONB, walidację, JWT, uprawnienia, izolację odczytów i zapisów, próby nadpisania tenanta oraz granice zależności projektów. Testy architektury na tym etapie analizują referencje projektów.

Wersje pakietów znajdują się w `Directory.Packages.props`. Repozytorium używa Git SHA-1, zgodnego z Fork i mechanizmem SourceLink w SDK .NET 10; dodatkowe obejście konfiguracji Git nie jest potrzebne.

## Dodawanie modułu

Agenty AI korzystają z [AGENTS.md](AGENTS.md) i wskazanego tam katalogu 13 skilli w `../.agents/skills/`. Instrukcje obejmują specyfikacje, moduły, encje, CRUD, uprawnienia, zdarzenia, wyszukiwanie, workflow, integracje, strony, widgety, testy i review. Szczegóły procesu opisuje [specyfikacja rozwoju przez AI](specs/ai-development.md).

Przykładowe zlecenie: „Użyj crm-create-spec, aby opisać moduł Contacts w specs/contacts.md, z kryteriami izolacji tenantów i uprawnień”. Przy zleceniu implementacji modułu zastosuj `crm-create-module` oraz instrukcje właściwe dla jego funkcjonalności.

Szablon nowej specyfikacji: [specs/_template.md](specs/_template.md). Skille frontendu i przyszłych silników wskazują wymagane fundamenty; ich obecność nie oznacza gotowej implementacji tych obszarów.

1. Zapisz wymagania i kryteria akceptacji w `specs/`.
2. Utwórz bibliotekę `src/Modules/<Nazwa>/OpenNexus.Modules.<Nazwa>.csproj` i dodaj ją do solution oraz referencji hosta.
3. Zaimplementuj publiczny, bezparametrowy `IModule`; jego `Id` musi być unikalne. Host sam wykryje bibliotekę, bez zmian w `Program.cs`.
4. Dodaj własny DbContext, schemat bazy, migracje, polityki uprawnień, endpointy Vertical Slice i testy izolacji tenantów.
5. Publikuj kontrakty i zdarzenia w `Contracts/`. Nie odwołuj się do DbContext ani encji innego modułu. Dla komunikacji między modułami wydziel osobne biblioteki kontraktów.

Obecny Event Bus działa sekwencyjnie w pamięci, po zapisie klienta. Nie gwarantuje ponowienia ani atomowości zapisu i publikacji. Operacje biznesowe wymagające niezawodnej dostawy muszą najpierw otrzymać Transactional Outbox.
