---
name: crm-create-crud
description: Implementuj lub rozszerz endpointy CRUD OpenNexus jako Minimal API i Vertical Slice z DTO, walidacją i autoryzacją.
---

# Endpointy CRUD

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację i [referencyjny slice tworzenia klienta](../../../api/src/Modules/Customers/Features/CreateCustomer/CreateCustomerEndpoint.cs).

- Każda operacja ma slice w `Features/<Operacja>` i jest mapowana przez właściciela modułu. Stosuj [crm-ddd](../crm-ddd/SKILL.md): endpoint wysyła żądanie przez Mediator, handler koordynuje operację, a agregat chroni reguły domenowe.
- Używaj wejściowych i wyjściowych DTO w `Contracts`; nie binduj encji EF. W danych wejściowych nie udostępniaj `TenantId`, znaczników czasu ani pól zastrzeżonych dla serwera.
- Rejestruj walidatory komend i zapytań w pipeline FluentValidation, np. `AddInputValidation<TCommand,TInput>()`, a dla list `PagedRequestValidator<T>`. Wyjątki walidacji są mapowane na ValidationProblem na granicy HTTP. Nie dodawaj ponownie filtrów endpointów. Określ reguły dla pól opcjonalnych oraz semantykę aktualizacji: bieżący `PUT` Customers zastępuje wartości, w tym Custom Fields.
- Mapuj jawne uprawnienia dla każdej operacji. Wszystkie odczyty i zapisy przechodzą przez tenantowy DbContext; brak rekordu w bieżącym tenancie daje 404 także wtedy, gdy identyfikator istnieje w innej firmie.
- Lista ma walidowaną paginację, limit rozmiaru strony i stabilne sortowanie. Filtry oraz total count podlegają temu samemu ograniczeniu tenanta; parametry sortowania mapuj do dozwolonych pól.
- Tworzenie zwraca 201 z `Location`, odczyt/aktualizacja 200, skuteczne usunięcie 204. Dodatkowe błędy domenowe opisz w specyfikacji i OpenAPI zgodnie z rzeczywistym zachowaniem.
- Przekazuj `CancellationToken` do zapytań i zapisów. Nie deklaruj atomowości zapisu i publikacji przez obecny InProcessEventBus; niezawodne skutki biznesowe wymagają Outbox.

Uzupełnij plik żądań `.http` i testy API. Sprawdź walidację, limity listy, 401/403, brak możliwości nadpisania tenanta oraz odczyt/aktualizację/usunięcie rekordu innej firmy.
