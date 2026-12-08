# OpenNexusApi: inicjalizacja platformy

> Current delivery foundation: [Audit and reliable events](audit-reliable-events.md) adds persistent audit and PostgreSQL-backed Wolverine Outbox/Inbox over RabbitMQ. Earlier exclusions below describe the original scope. Redis caching remains unimplemented.


Źródło: „Opis CRM w .NET.pdf”, w szczególności architektura i moduły (strony 1-3), JSONB i zdarzenia (5-7), multi-tenancy (7-8) oraz stack i kolejność prac (10).

## Decyzje

- Backend .NET 10 i Minimal API, modularny monolit z Vertical Slice wewnątrz modułu.
- PostgreSQL i EF Core 10; osobny schemat, DbContext i migracje każdego modułu.
- `OpenNexusApi` jako host i solution; `OpenNexus.Platform.*` i `OpenNexus.Modules.*` jako biblioteki.
- Wspólny rdzeń zawiera kontrakty modułów, zdarzeń, tenantów i paginacji.
- Odkrywanie modułów przez skanowanie bibliotek z prefiksem `OpenNexus.Modules.` z katalogu wyjściowego. Biblioteki są zaufanym kodem aplikacji, nie pluginami ładowanymi od użytkowników.
- Endpointy wykonują komendy/zapytania przez Wolverine InvokeAsync; handlery koordynują aplikację i wywołują agregaty w osobnych projektach Domain. Wspólne middleware realizuje autoryzację i sekwencyjny FluentValidation także poza HTTP. Szczegóły: [DDD i CQRS](ddd-refactor.md), [Wolverine](wolverine-refactor.md).
- Uwierzytelnianie JWT przez dostawcę tożsamości; autoryzacja przez bieżące członkostwa i role w bazie Directory. Claimy permission nie nadają praw. Bez lokalnego mechanizmu haseł i wydawania tokenów. Zakres opisuje [Directory & Access](directory-access.md).
- Tenant pochodzi z jednego podpisanego claimu `tenant_id`. Izolacja opiera się na query filter, kontroli zapisów i `TenantId` w predykacie SQL UPDATE/DELETE. Nowe relacje między encjami firmowymi wymagają kluczy obcych `(TenantId, Id)`.
- SQL bezpośredni, `ExecuteUpdate`/`ExecuteDelete` oraz `IgnoreQueryFilters` nie są publiczną ścieżką dostępu do danych. Ich ewentualne użycie wymaga osobnego przeglądu izolacji i testów. PostgreSQL RLS pozostaje kolejnym możliwym poziomem ochrony.
- Brak automatycznej migracji przy starcie hosta; jawne wdrażanie migracji przez EF CLI.

## Kryteria akceptacji inicjalizacji

- [x] Solution kompiluje się na SDK .NET 10.
- [x] `Program.cs` ogranicza się do składania platformy i modułów.
- [x] Rejestr modułów wykrywa Customers i mapuje jego endpointy.
- [x] CRUD klientów działa z PostgreSQL i przechowuje pola dodatkowe jako JSONB.
- [x] API waliduje dane, ogranicza paginację i zwraca Problem Details przy błędach walidacji.
- [x] Niepodpisany/nieprawidłowo podpisany token nie daje dostępu do danych.
- [x] Operacje wymagają odpowiednich uprawnień oraz poprawnego tenanta.
- [x] Firma B nie może odczytać, zmienić ani usunąć klientów firmy A.
- [x] Payload nie może nadpisać TenantId ani znaczników czasu.
- [x] Warstwa zapisu odrzuca obcego tenanta oraz odłączone encje podszywające się pod rekord innej firmy.
- [x] Migracja jest wersjonowana w module.
- [x] Testy korzystają z jednorazowego PostgreSQL i rzeczywistej walidacji JWT.
- [x] Readiness sprawdza połączenie z bazą oraz oczekujące migracje.
- [x] Granice referencji platforma/moduły mają test architektury.

## Kolejne etapy z PDF

1. Katalog tenantów, profile użytkowników, członkostwa i role zostały zrealizowane w [Directory & Access MVP](directory-access.md). Pozostają log audytowy, zaproszenia i integracja wybranego dostawcy tożsamości w docelowym środowisku.
2. Generyczny silnik CRUD oraz aplikacja Angular i współdzielone komponenty formularzy/tabel.
3. [Metadane i Custom Fields](metadata-custom-fields.md) udostępniają tenantowe definicje, walidację typów, uprawnienia pól, archiwizację, filtr skalarny i indeks GIN. Legacy JSONB pozostaje obsługiwany do konfiguracji schematu; brak jeszcze frontendu konfiguratora, zaawansowanego filtrowania, rejestru rozszerzeń UI, widget injection i dynamicznego menu.
4. Szablony `dotnet new crm-module`, OpenSpec i dalsze testy architektury. Instrukcje agentów, 15 skilli w języku angielskim (w tym DDD i Wolverine), szablon specyfikacji i testy granic Domain są już dostępne; zakres opisuje [rozwój przez AI](ai-development.md).
5. [Contacts i Activities](contacts-activities.md) są dostępne jako API z CRUD, metadanymi/Custom Fields, kontrolą wersji i publicznymi kontraktami lookup. [Sales](sales.md) dodaje pipeline’y, szanse sprzedaży, oferty/zamówienia i konwersję. Pozostają płatności, realizacja, faktury, przypisywanie aktywności, przypomnienia, kalendarze i kolejne moduły.
6. Transactional Outbox, integracja transportu RabbitMQ i cache Redis, OpenSearch/pgvector i `ISearchProvider`, workflows, powiadomienia i SignalR. Kontenery Redis/RabbitMQ są już dostępne w lokalnym Compose i uruchamiane przez profil Visual Studio; integracje aplikacyjne pozostają do implementacji.
7. Telemetria OpenTelemetry/Grafana, generowanie klienta API przez NSwag, testy UI Playwright, pipeline wdrożeniowy i kolejne moduły biznesowe.

Powyższe elementy nie są przedstawiane jako gotowe integracje. Inicjalizacja dostarcza działający wzorzec backendu i fundament do ich stopniowej realizacji.
