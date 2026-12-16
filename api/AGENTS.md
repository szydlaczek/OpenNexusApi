# Konwencje OpenNexusApi

## Kontekst projektu

- Polecenia w tym pliku wykonuj z katalogu `api`.
- Działający wzorzec backendu to `src/Modules/Customers`; testy referencyjne znajdują się w `tests/OpenNexusApi.Tests`.
- JWT uwierzytelnia zewnętrzną tożsamość `(iss, sub)` i wskazuje `tenant_id`. Directory zarządza profilami, firmami, członkostwami i rolami; dostęp rozstrzyga baza przy każdym żądaniu. Claimy `permission`/`role` nie nadają praw.
- Directory also owns [tenant API keys](specs/api-keys.md). Preserve one-time random secrets, hashed storage, expiry/rotation/revocation, immutable sponsorship and current key/sponsor/eligible-grant intersection. Machines are never Owner; IdentityRequest and HumanPermissionRequest reject them. Key administration reloads human grants under the tenant lock; credentials/digests never enter DTO reads, audit/event values or logs.
- Integrations owns [outbound webhooks](specs/webhooks.md): encrypted recoverable signing secrets, human-only administration, canonical metadata-only fanout and durable per-subscription delivery. Preserve subscriber receipt/effect atomicity, current Directory sponsor checks, connection-time public-IP pinning, no redirects/proxies, stable idempotency IDs and bounded attempts. Operations Received means local subscriber acceptance, not remote HTTP success.
- Pierwsze firmy tworzą tylko pary Issuer/Subject z `Directory:ProvisioningAdministrators` (domyślnie pusto). Nie dodawaj automatycznego administratora deweloperskiego ani obejścia dostępu do danych innych firm.
- Compose uruchamia PostgreSQL, Redis i RabbitMQ. Audyt i źródłowy Outbox zapisują się atomowo przez TenantDbContext; relay przekazuje zdarzenia do trwałego Wolverine Outbox/Inbox przez RabbitMQ. Redis nadal nie ma integracji cache. Patrz [specyfikacja](specs/audit-reliable-events.md).
- Metadata udostępnia rejestr encji oraz tenantowe definicje Custom Fields, walidację, prawa pól i filtry skalarne Customers. Kontrakty `EntityMetadata`/`ICustomFieldService` są w Platform.Core; szczegóły w [specyfikacji](specs/metadata-custom-fields.md).
- Registered entities declare real operations, version locations, unconditional/conditional grants and Domain-backed status metadata; see [META-02](specs/entity-capabilities.md). Capabilities are entity-level permission prerequisites, never record authorization. Preserve no-store responses, field redaction, current Directory access and independent command enforcement.
- Contacts i Activities udostępniają CRUD, wersjonowanie, terminy/statusy i Custom Fields. Publiczne kontrakty lookup Customers/Contacts są w osobnych bibliotekach `PublicContracts`; szczegóły i kolejność migracji opisuje [specyfikacja](specs/contacts-activities.md).
- Sales obejmuje pipeline/stages, Opportunities, Quotes/Orders i atomową konwersję. Reguły, waluty, numeracja i blokady są w [specyfikacji](specs/sales.md); stosuj [crm-sales](../.agents/skills/crm-sales/SKILL.md).
- Sales opportunities support one optional primary contact through Contacts PublicContracts. Preserve the tenant/contact/customer composite FK, nullable standalone Contacts, lookup/filter grants and restricted contact deletion/reparenting; apply the Contacts principal-index migration before Sales. See [SAL-02](specs/opportunity-contacts.md).
- [GEN-01](specs/module-template.md) provides local `crm-module`, `crm-read`, `crm-command`, `crm-metadata` and `crm-read-test` templates. Validate in isolation. Both handlers deny all requests. Authorization design and registration remain separate.
- Nie ma jeszcze frontendu, silnika rozszerzeń UI, `ISearchProvider` ani silnika workflow. [SEARCH-01](specs/cross-module-search.md) exposes human-only Customer and Contact name navigation at `POST /api/search`. Keep totals internal. Preserve both source grants and fresh request scopes. Zweryfikuj stan kodu przed ich wykorzystaniem.

## Architektura

- Przed zmianą przeczytaj `README.md` i właściwą specyfikację w `specs/`.
- Dla nowych funkcjonalności zapisz kryteria akceptacji w `specs/` przed implementacją.
- Stosuj .NET 10, Minimal API, modularny monolit, DDD wewnątrz kontekstów i Vertical Slice.
- Domain modułu jest osobnym projektem i zależy wyłącznie od `OpenNexus.Platform.Domain` oraz BCL. Nie referencjonuje Core, Application, EF Core, FluentValidation, Wolverine ani ASP.NET Core.
- Agregaty mają fabryki, prywatne settery i kontrolowane metody zmiany stanu. Niezmienniki i reguły przekrojowe agregatów należą do domeny; aplikacja dostarcza fakty i granicę transakcji, w tym blokadę ostatniego Owner.
- Endpointy wykonują komendy/zapytania przez `Wolverine.IMessageBus.InvokeAsync<TResponse>` z jawnym typem odpowiedzi. Publiczne klasy kończące się na Handler w Features mają metodę Handle/HandleAsync przyjmującą żądanie jako pierwszy parametr. Koordynują DbContext, transakcje i zdarzenia, wywołując zachowanie domeny. Nie zwracają IResult ani nie odwołują się do HttpContext; nie wymagają interfejsów Mediator/MediatR.
- Każde żądanie dziedziczy po właściwym `IdentityRequest`, `MembershipRequest`, `PermissionRequest` or human-only `HumanPermissionRequest`. `ApplicationRequestPolicy` stosuje middleware Wolverine: najpierw autoryzacja, potem sekwencyjny FluentValidation, także poza HTTP. Rejestruj walidatory komend/zapytań, nie filtry endpointów. Zachowuj scoped DI oraz jawne konfiguracje `AlwaysUseServiceLocationFor` dla kontekstów/opcji EF, usług dostępu, walidatorów i IAuditActor.
- Platforma nie zależy od hosta ani modułów biznesowych.
- Moduły nie odwołują się do encji, DbContext ani wewnętrznych implementacji innych modułów. Współpracują przez publiczne kontrakty i zdarzenia. W razie potrzeby wydziel biblioteki kontraktów.
- Moduł ma własny `IModule`, projekt w `Domain`, katalogi `Features`, `Contracts`, `Permissions`, `Persistence` i własne migracje/schemat PostgreSQL. Projekt implementacji wyklucza `Domain/**/*.cs` z Compile i referencjonuje swój projekt domenowy.
- Dodanie modułu wymaga referencji projektu w hoście i solution; rejestrację wykonuje skanowanie bibliotek. Konfiguracja Wolverine uwzględnia assembly zarejestrowanych modułów po AddModules. Nie dodawaj rejestracji modułów ani biznesowych handlerów do `Program.cs`.
- Gdy komunikacja wymaga nowej biblioteki kontraktów, wydziel ją poza implementację modułu i rozszerz test granic zależności o dozwolone kontrakty; zachowaj zakaz referencji do implementacji innych modułów.
- Biblioteki `PublicContracts/OpenNexus.Modules.<Name>.Contracts.csproj` zależą wyłącznie od BCL; implementacja wyklucza `PublicContracts/**/*.cs` z Compile. Testy dopuszczają takie publiczne kontrakty, a nie Domain ani implementacje innych modułów.

## Dane i bezpieczeństwo

- Każda encja firmowa dziedziczy po `TenantEntity`. Jej kontekst dziedziczy po `TenantDbContext`, stosuje query filter na bieżący tenant i konfiguruje `TenantId` jako concurrency token.
- For human JWT requests, tenant comes from the signed `tenant_id` claim. For machine requests, the ApiKey handler assigns it only after verifying the stored credential and current sponsor access. Never trust tenant identifiers from payloads, query strings or custom headers. Preserve the trusted authentication-type boundary; JWT claims cannot impersonate an API-key principal.
- Relacje encji firmowych muszą zawierać `TenantId` w kluczu obcym i kluczu docelowym.
- Kontakty i aktywności mają jawne międzykontekstowe klucze obce w migracjach, bez mapowania obcych encji EF. Stosuj migracje w kolejności Operations, Directory, Customers, Metadata, Contacts, Activities, Sales, Integrations; cofaj w odwrotnej kolejności zależności. Nie kasuj historii kaskadowo.
- Nie omijaj izolacji przez `IgnoreQueryFilters`, surowy SQL ani zbiorcze operacje EF bez jawnej potrzeby i testów bezpieczeństwa.
- Wymagaj uprawnień osobno dla odczytu, tworzenia, aktualizacji i usuwania.
- Rejestruj nazwy i polityki przez `services.AddPermissions(...)`, aby katalog uprawnień i Owner widziały nowe operacje. Platform.Security korzysta z kontraktu `IUserAccessService`, którego implementację dostarcza Directory.
- Tenant i UserProfile są globalnymi korzeniami Directory. Zapytania o własne firmy mogą świadomie używać `IgnoreQueryFilters` wyłącznie po zweryfikowanym issuer/subject. Zmiany członkostw/ról wymagają transakcyjnej blokady bieżącego tenanta i ochrony ostatniego aktywnego Owner.
- Directory mutations require the caller's expectedVersion, enforced by aggregate methods and EF concurrency tokens; preserve the flat request contract, first-profile version 0 semantics and narrow provisioner target read described in [DIR-02](specs/directory-concurrency.md). Do not retry stale business writes automatically or replace the expected version with a fresh server read.
- Customers PUT uses flat UpdateCustomerInput with required positive expectedVersion; DELETE requires its version query parameter. Preserve both TenantId and Version concurrency predicates, schema/row locks, early stale checks, protected Custom Fields and atomic audit/source events; see [CUST-01](specs/customer-concurrency.md). POST remains unversioned input and creates version 1.
- Używaj DTO, FluentValidation, paginacji z limitem i UTC dla znaczników czasu.
- Encje z Custom Fields rejestrują metadane w module. Zapisy pobierają aktualny `ICustomFieldSchema` pod współdzieloną transakcyjną blokadą `EntitySchemaLocks`, wywołują `PrepareWrite` i zachowują chronione wartości. Każda odpowiedź przechodzi przez `Read`; filtry wymagają prawa odczytu pola. Zmiany definicji należą do Metadata i korzystają z blokady wyłącznej. Nie odwołuj się do DbContext Metadata z innego modułu.
- Nie zapisuj sekretów ani tokenów w repozytorium. Wersje NuGet zmieniaj w `Directory.Packages.props`.
- Zachowuj IAuditActor oraz base.OnModelCreating w kontekstach modułów. OperationsDbContext zarządza wspólnymi tabelami audytu, Outbox i potwierdzeń; mapowania modułów wykluczają je z migracji. Audyt nie kopiuje wartości pól. Nie publikuj zdarzeń po commicie. Relay działa bez HttpContext; jedynym wyjątkiem infrastrukturalnym w polityce Wolverine jest sealed RecordedChange z identyfikatorem kanonicznego zdarzenia. Canonical subscribers implement IRecordedChangeSubscriber and receive only database-resolved metadata before the operational receipt. Each owns transactional deduplication/effects. Background membership checks use IMembershipAccessReader with persisted identity and explicit tenant predicates; never accept identity from broker headers. Delivery remains at least once.

## Weryfikacja

- Dla zmian kodu uruchom `dotnet build OpenNexusApi.slnx` i testy adekwatne do zmiany. Zmiany samych instrukcji lub specyfikacji sprawdzaj pod kątem formatu, odnośników i zgodności z kodem.
- Testy integracyjne wymagają Docker Desktop i tworzą własny PostgreSQL przez Testcontainers.
- Zmiany persistence/autoryzacji muszą obejmować testy izolacji tenantów, w tym zapisów.
- Nowe migracje generuj EF CLI z modułem jako projektem i hostem jako startup project.
- Zachowuj opis rzeczywistego zakresu inicjalizacji i aktualizuj dokumentację przy rozszerzeniach.
- Testuj reguły agregatów bez bazy oraz middleware Wolverine przez bezpośrednie `IMessageBus.InvokeAsync<TResponse>`. Sprawdzaj kolejność autoryzacji i walidacji oraz scoped DI. Testy API/PostgreSQL zachowują kontrolę izolacji i współbieżności. README utrzymuj w języku angielskim.

## Dobór skilla

Skille są wersjonowane razem z repozytorium w `../.agents/skills/`. Dla zadania przekrojowego dobierz potrzebne skille; nie wykonuj automatycznie całego katalogu.

Write and maintain all project skills in English, including YAML descriptions, headings, instructions, examples and any supporting resources. This applies to both new skills and updates to existing skills.

| Zadanie | Instrukcja |
| --- | --- |
| Model domenowy, DDD i CQRS z walidacją | [crm-ddd](../.agents/skills/crm-ddd/SKILL.md) |
| Wolverine commands, queries, handlers and middleware | [crm-wolverine](../.agents/skills/crm-wolverine/SKILL.md) |
| Specyfikacja i kryteria akceptacji | [crm-create-spec](../.agents/skills/crm-create-spec/SKILL.md) |
| Sales: pipeline, opportunities, quotes/orders | [crm-sales](../.agents/skills/crm-sales/SKILL.md) |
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

- Przed rozpoczęciem sprawdź [ROADMAP.md](../ROADMAP.md). To wspólny plan i bieżące statusy; szczegółowe kontrakty pozostają w specs. W tej samej zmianie aktualizuj właściwe ID, status, pozostały zakres i weryfikację. Po przerwaniu pozostaw dokładny punkt wznowienia; nie oznaczaj częściowej pracy jako Done ani nie commituj nieukończonej implementacji z powodu limitu czasu/tokenów. Proponowane zadanie pozostaje Planned do rzeczywistego rozpoczęcia. Plan i nowe wpisy utrzymuj po angielsku.
- Dla nowej funkcjonalności zapisz cel, zakres, kontrakty, wpływ na tenantów i mierzalne kryteria w `specs/`, korzystając z [_template.md](specs/_template.md). Dla drobnej poprawki wykorzystaj istniejącą specyfikację lub kryteria zadania.
- Rozdziel wymagania z zadania od założeń i odłożonych etapów. Korzystaj z istniejących mechanizmów; potrzebny brakujący fundament uwzględnij w zakresie zamiast tworzyć pozorną integrację.
- Nie zmieniaj źródła tenanta, sposobu uruchamiania infrastruktury ani granic modułów przy okazji innej funkcjonalności.
- Powiąż kryteria akceptacji z testami lub konkretną kontrolą ręczną. W wyniku podaj wykonane zmiany, wyniki sprawdzeń i rzeczywiste ograniczenia.
- Sama specyfikacja lub review nie upoważnia do implementacji, publikacji ani wykonywania operacji w zewnętrznych systemach.
