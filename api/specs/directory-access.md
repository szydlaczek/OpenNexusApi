# Directory & Access MVP

> DIR-02 update: [Directory optimistic concurrency](directory-concurrency.md) requires expectedVersion for edits and role deletion, exposes response versions and defines first-profile creation and provisioner target reads. The original MVP description below is historical where these contracts differ.

> Current delivery foundation: [Audit and reliable events](audit-reliable-events.md) adds persistent audit and PostgreSQL-backed Wolverine Outbox/Inbox over RabbitMQ. Earlier exclusions below describe the original scope. Redis caching remains unimplemented.


Status: zrealizowano
Właściciel: moduł Directory oraz kontrakty i polityki Platform.Security/Core.

## Cel

Użytkownik zalogowany przez zewnętrznego dostawcę JWT pracuje wyłącznie w aktywnej firmie, w której ma aktywne członkostwo. Role i uprawnienia są zarządzane w bazie API; zmiana roli, odebranie członkostwa lub wyłączenie firmy blokują kolejne żądanie bez czekania na wygaśnięcie tokenu.

## Model i granice

- `Tenant`: środowisko klienta aplikacji, nie kontrahent CRM. Ma nazwę i stan aktywności.
- `UserProfile`: globalna tożsamość identyfikowana parą `(Issuer, Subject)`, nazwa wyświetlana i opcjonalny e-mail. E-mail nie jest kluczem tożsamości.
- `Membership`: przypisanie profilu do firmy, stan aktywności i przypisane role.
- `Role`: nazwa oraz jawny zestaw zarejestrowanych uprawnień, w obrębie firmy.
- `MembershipRole`: powiązanie zabezpieczone złożonymi kluczami obcymi z TenantId.
- Tenant i profil są globalnymi korzeniami katalogu. Role, członkostwa i przypisania są encjami firmowymi z filtrem i ochroną zapisu. Globalne zapytania o członkostwa służą wyłącznie listowaniu firm bieżącej, zweryfikowanej tożsamości i są testowane osobno.
- Customers nie referencjonuje Directory. Platform.Security korzysta z kontraktu dostępu z Core; implementacja zapytań znajduje się w module Directory.

## Uwierzytelnienie i autoryzacja

JWT nadal odpowiada za uwierzytelnienie, issuer, subject i pojedynczy podpisany `tenant_id`. Uprawnienia i role z JWT nie nadają dostępu do danych biznesowych. Aktualny dostęp rozstrzyga baza; nie stosujemy cache między żądaniami. Zmiany obowiązują od następnego żądania, a nie retroaktywnie dla operacji już trwającej.

Token musi mieć jedno niepuste `iss` i jedno niepuste `sub`. Tenant nie może pochodzić z nagłówka ani payloadu. Wybór innej firmy wymaga tokenu dostawcy tożsamości z odpowiednim `tenant_id`; API nie wydaje własnych tokenów i nie dodaje nagłówkowego obejścia.

Polityki modułów wymagają aktywnej firmy, profilu, członkostwa i bieżącego uprawnienia. Rejestr modułów również wymaga aktywnego członkostwa. `/api/me` i lista własnych firm są dostępne po uwierzytelnieniu bez aktywnego tenanta, aby użytkownik mógł zobaczyć swój stan dostępu.

## Pierwszy administrator i ochrona zarządzania

Konfiguracja `Directory:ProvisioningAdministrators` jest jawną listą par Issuer/Subject; domyślnie jest pusta. Tylko te tożsamości tworzą firmy oraz mogą przywrócić wyłączoną firmę. Konfiguracja nie daje dostępu do klientów ani innych danych firmowych.

Utworzenie firmy atomowo tworzy profil właściciela (jeśli go nie ma), rolę systemową Owner i aktywne członkostwo. Opcjonalne ID firmy pozwala świadomie przypisać istniejące lokalne dane Customers do katalogu. Domyślnie ID generuje serwer.

Owner ma wszystkie zarejestrowane uprawnienia, nadal wyłącznie w swojej aktywnej firmie. Roli Owner nie można zmienić ani usunąć. Tylko właściciel może nadać rolę Owner. Nie można wyłączyć ani zdegradować ostatniego aktywnego właściciela; operacje członkostw i ról są serializowane blokadą wiersza tenanta w transakcji PostgreSQL. Surowe SQL służy wyłącznie tej jawnej, tenantowej blokadzie, bez omijania kontroli danych biznesowych.

Zarządzający rolami/członkostwami nie może przyznać uprawnień szerszych od swoich ani zmieniać roli o szerszych uprawnieniach. Roli przypisanej do członkostwa nie można usunąć. Przy próbie powiązania z rolą innej firmy API odrzuca operację, a dodatkowo chroni ją FK.

## API

| Metoda | Ścieżka | Dostęp i zachowanie |
| --- | --- | --- |
| GET / PUT | `/api/me` | Własny profil, stan bieżącego dostępu / aktualizacja nazwy i e-maila |
| GET | `/api/tenants` | Wyłącznie własne aktywne członkostwa w aktywnych firmach |
| GET | `/api/tenants/{id}` | Szczegóły jednej własnej aktywnej firmy |
| POST | `/api/tenants` | Skonfigurowany provisioning administrator; atomowe utworzenie firmy i Owner |
| PUT | `/api/tenants/{id}` | Zarządzający bieżącą firmą; provisioning administrator może również ją przywrócić |
| GET | `/api/permissions` | Katalog zarejestrowanych uprawnień dla zarządzającego rolami |
| GET / POST | `/api/roles` | Lista / utworzenie roli bieżącej firmy |
| GET | `/api/roles/{id}` | Szczegóły roli bieżącej firmy |
| PUT / DELETE | `/api/roles/{id}` | Edycja / usunięcie nieużywanej roli bieżącej firmy |
| GET / POST | `/api/memberships` | Lista / dodanie użytkownika przez parę issuer i subject |
| GET | `/api/memberships/{id}` | Szczegóły członkostwa bieżącej firmy |
| PUT | `/api/memberships/{id}` | Stan aktywności i zastąpienie przypisanych ról |

Listy firm, ról i członkostw są stronicowane z limitem 100. Dane wejściowe mają DTO i FluentValidation. Nieuprawniony dostęp daje 401/403; rekord poza bieżącą firmą 404; duplikat lub naruszenie reguły ostatniego Owner 409. Nie ujawniamy szczegółów SQL.

## Migracja i zgodność

Moduł ma `DirectoryDbContext`, schemat `directory`, własną historię migracji i healthcheck `ready`. Migracja nie przepisuje danych Customers i nie jest wykonywana automatycznie przy starcie. Istniejący użytkownicy tokenów deweloperskich wymagają skonfigurowania pierwszego administratora i utworzenia firmy o właściwym ID; dotychczasowe claimy `permission` przestają wystarczać do autoryzacji.

Wycofanie migracji usuwa katalog i role, dlatego wymaga zachowania kopii danych. Przed usunięciem schematu należy wycofać integrację polityk z katalogiem; nie wolno zostawić otwartego dostępu przy awarii bazy.

Poza zakresem: hasła i wydawanie JWT, zaproszenia e-mail, hierarchia organizacji w tenancie, pełny audyt zmian, API keys, cache Redis, Outbox i transport RabbitMQ.

## Kryteria akceptacji

| ID | Oczekiwany wynik | Weryfikacja |
| --- | --- | --- |
| AC-01 | Utworzenie firmy wymaga skonfigurowanej tożsamości i tworzy Owner atomowo | Test API i bazy |
| AC-02 | Podpisany token i claim permission bez członkostwa nie dają dostępu do Customers | Test API z rzeczywistym JWT |
| AC-03 | Role z bazy dają odpowiedni dostęp bez permission w tokenie | Test CRUD |
| AC-04 | Zmiana roli, wyłączenie członkostwa i firmy blokują ten sam token w następnym żądaniu | Test API |
| AC-05 | Ta sama tożsamość widzi tylko swoje firmy; jednakowy subject u innego issuer nie jest tą samą osobą | Test API |
| AC-06 | Tenant B nie odczytuje ani nie edytuje członkostw/ról/klientów tenanta A | Test izolacji |
| AC-07 | Rola obcej firmy nie może zostać przypisana, także przez zapis bez endpointu | Test API i FK PostgreSQL |
| AC-08 | Ostatni Owner i systemowa rola Owner są chronieni, również przy równoległych operacjach | Test transakcji/API |
| AC-09 | Nie można przyznać szerszych praw niż własne ani usunąć przypisanej roli | Test API |
| AC-10 | Profil jest edytowany wyłącznie przez jego tożsamość; limity, walidacja i duplikaty mają jawne błędy | Test API |
| AC-11 | Oba DbContext mają zgodne migracje, readiness oraz przechodzą testy Customers i architektury | Build, testy, EF CLI |

## Wyniki realizacji

- Zrealizowano AC-01..AC-11. `DirectoryAccessTests` sprawdza bootstrap, uprawnienia z bazy, odwołanie dostępu dla tego samego JWT, izolację issuer/subject, odczyty i zapisy między tenantami, FK PostgreSQL, ochronę Owner i zakaz eskalacji praw. `ProvisioningOptionsTests` sprawdza wiązanie konfiguracji oraz odmowę przy pustej liście administratorów.
- `dotnet test OpenNexusApi.slnx --no-build --no-restore`: **41 zaliczonych, 0 błędów, 0 pominiętych**, z rzeczywistym PostgreSQL przez Testcontainers i walidacją podpisanych JWT. Kompilacja zakończyła się bez błędów i ostrzeżeń.
- Test równoległych degradacji pozostawia jednego aktywnego Owner. Osobny test synchronizuje żądanie po autoryzacji i sprawdza, że oczekująca na blokadę aktualizacja zwykłego właściciela nie przywróci firmy wyłączonej w międzyczasie.
- `dotnet ef migrations has-pending-model-changes` dla DirectoryDbContext i CustomersDbContext: brak zmian modelu względem migracji. Migracja InitialDirectory została również zastosowana w lokalnym kontenerze OpenNexus na porcie 5433; nie zmienia danych Customers.
- Zweryfikowano format 13 skilli, dokumentację i lokalne odnośniki. README zawiera konfigurację pierwszego administratora oraz procedurę utworzenia firmy; `Directory.http` zawiera żądania do ręcznego sprawdzenia API.
- Nie skonfigurowano automatycznie tożsamości administratora ani docelowego dostawcy OIDC. Te ustawienia należą do operatora konkretnego środowiska; pusta lista administratorów odmawia tworzenia firm.
