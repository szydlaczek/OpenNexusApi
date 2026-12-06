# Konwencje OpenNexusApi

## Kontekst projektu

- Polecenia w tym pliku wykonuj z katalogu `api`.
- Działający wzorzec backendu to `src/Modules/Customers`; testy referencyjne znajdują się w `tests/OpenNexusApi.Tests`.
- JWT uwierzytelnia zewnętrzną tożsamość `(iss, sub)` i wskazuje `tenant_id`. Directory zarządza profilami, firmami, członkostwami i rolami; dostęp rozstrzyga baza przy każdym żądaniu. Claimy `permission`/`role` nie nadają praw.
- Pierwsze firmy tworzą tylko pary Issuer/Subject z `Directory:ProvisioningAdministrators` (domyślnie pusto). Nie dodawaj automatycznego administratora deweloperskiego ani obejścia dostępu do danych innych firm.
- Redis i RabbitMQ są uruchamiane przez lokalny Compose; aplikacja nie ma jeszcze cache Redis ani transportu RabbitMQ/Outbox.
- Nie ma jeszcze frontendu, generatorów `dotnet new crm-*`, silnika rozszerzeń, definicji Custom Fields, `ISearchProvider`, wyszukiwarki ani silnika workflow. Zweryfikuj stan kodu przed ich wykorzystaniem.

## Architektura

- Przed zmianą przeczytaj `README.md` i właściwą specyfikację w `specs/`.
- Dla nowych funkcjonalności zapisz kryteria akceptacji w `specs/` przed implementacją.
- Stosuj .NET 10, Minimal API, modularny monolit i Vertical Slice.
- Platforma nie zależy od hosta ani modułów biznesowych.
- Moduły nie odwołują się do encji, DbContext ani wewnętrznych implementacji innych modułów. Współpracują przez publiczne kontrakty i zdarzenia. W razie potrzeby wydziel biblioteki kontraktów.
- Moduł ma własny `IModule`, katalogi `Domain`, `Features`, `Contracts`, `Permissions`, `Persistence` i własne migracje/schemat PostgreSQL.
- Dodanie modułu wymaga referencji projektu w hoście i solution; rejestrację wykonuje skanowanie bibliotek. Nie dodawaj rejestracji modułów do `Program.cs`.
- Gdy komunikacja wymaga nowej biblioteki kontraktów, wydziel ją poza implementację modułu i rozszerz test granic zależności o dozwolone kontrakty; zachowaj zakaz referencji do implementacji innych modułów.

## Dane i bezpieczeństwo

- Każda encja firmowa dziedziczy po `TenantEntity`. Jej kontekst dziedziczy po `TenantDbContext`, stosuje query filter na bieżący tenant i konfiguruje `TenantId` jako concurrency token.
- Tenant pochodzi wyłącznie z podpisanego claimu `tenant_id`; nie ufaj identyfikatorom firm przesłanym w payloadzie, query string ani nagłówkach.
- Relacje encji firmowych muszą zawierać `TenantId` w kluczu obcym i kluczu docelowym.
- Nie omijaj izolacji przez `IgnoreQueryFilters`, surowy SQL ani zbiorcze operacje EF bez jawnej potrzeby i testów bezpieczeństwa.
- Wymagaj uprawnień osobno dla odczytu, tworzenia, aktualizacji i usuwania.
- Rejestruj nazwy i polityki przez `services.AddPermissions(...)`, aby katalog uprawnień i Owner widziały nowe operacje. Platform.Security korzysta z kontraktu `IUserAccessService`, którego implementację dostarcza Directory.
- Tenant i UserProfile są globalnymi korzeniami Directory. Zapytania o własne firmy mogą świadomie używać `IgnoreQueryFilters` wyłącznie po zweryfikowanym issuer/subject. Zmiany członkostw/ról wymagają transakcyjnej blokady bieżącego tenanta i ochrony ostatniego aktywnego Owner.
- Używaj DTO, FluentValidation, paginacji z limitem i UTC dla znaczników czasu.
- Nie zapisuj sekretów ani tokenów w repozytorium. Wersje NuGet zmieniaj w `Directory.Packages.props`.
- InProcessEventBus nie ma gwarancji dostawy; przed niezawodnymi skutkami biznesowymi zaimplementuj Transactional Outbox.

## Weryfikacja

- Dla zmian kodu uruchom `dotnet build OpenNexusApi.slnx` i testy adekwatne do zmiany. Zmiany samych instrukcji lub specyfikacji sprawdzaj pod kątem formatu, odnośników i zgodności z kodem.
- Testy integracyjne wymagają Docker Desktop i tworzą własny PostgreSQL przez Testcontainers.
- Zmiany persistence/autoryzacji muszą obejmować testy izolacji tenantów, w tym zapisów.
- Nowe migracje generuj EF CLI z modułem jako projektem i hostem jako startup project.
- Zachowuj opis rzeczywistego zakresu inicjalizacji i aktualizuj dokumentację przy rozszerzeniach.

## Dobór skilla

Skille są wersjonowane razem z repozytorium w `../.agents/skills/`. Dla zadania przekrojowego dobierz potrzebne skille; nie wykonuj automatycznie całego katalogu.

| Zadanie | Instrukcja |
| --- | --- |
| Specyfikacja i kryteria akceptacji | [crm-create-spec](../.agents/skills/crm-create-spec/SKILL.md) |
| Nowy moduł biznesowy | [crm-create-module](../.agents/skills/crm-create-module/SKILL.md) |
| Encja, relacje i migracja | [crm-create-entity](../.agents/skills/crm-create-entity/SKILL.md) |
| Endpointy CRUD | [crm-create-crud](../.agents/skills/crm-create-crud/SKILL.md) |
| Uprawnienia i dostęp | [crm-create-permission](../.agents/skills/crm-create-permission/SKILL.md) |
| Subskrypcja zdarzeń | [crm-create-subscriber](../.agents/skills/crm-create-subscriber/SKILL.md) |
| Indeksowanie i wyszukiwanie | [crm-create-search](../.agents/skills/crm-create-search/SKILL.md) |
| Workflow i przejścia stanów | [crm-create-workflow](../.agents/skills/crm-create-workflow/SKILL.md) |
| Integracja z systemem zewnętrznym | [crm-create-integration](../.agents/skills/crm-create-integration/SKILL.md) |
| Strona Angular | [crm-create-page](../.agents/skills/crm-create-page/SKILL.md) |
| Widget i rozszerzenie UI | [crm-create-widget](../.agents/skills/crm-create-widget/SKILL.md) |
| Testy funkcjonalności i architektury | [crm-create-tests](../.agents/skills/crm-create-tests/SKILL.md) |
| Przegląd zgodności i regresji | [crm-review](../.agents/skills/crm-review/SKILL.md) |

## Przebieg zadania

- Dla nowej funkcjonalności zapisz cel, zakres, kontrakty, wpływ na tenantów i mierzalne kryteria w `specs/`, korzystając z [_template.md](specs/_template.md). Dla drobnej poprawki wykorzystaj istniejącą specyfikację lub kryteria zadania.
- Rozdziel wymagania z zadania od założeń i odłożonych etapów. Korzystaj z istniejących mechanizmów; potrzebny brakujący fundament uwzględnij w zakresie zamiast tworzyć pozorną integrację.
- Nie zmieniaj źródła tenanta, sposobu uruchamiania infrastruktury ani granic modułów przy okazji innej funkcjonalności.
- Powiąż kryteria akceptacji z testami lub konkretną kontrolą ręczną. W wyniku podaj wykonane zmiany, wyniki sprawdzeń i rzeczywiste ograniczenia.
- Sama specyfikacja lub review nie upoważnia do implementacji, publikacji ani wykonywania operacji w zewnętrznych systemach.
