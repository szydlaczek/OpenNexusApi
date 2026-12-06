---
name: crm-create-subscriber
description: Dodaj subskrybenta zdarzeń OpenNexus z właściwym zakresem DI, kontekstem tenanta i gwarancjami odpowiednimi do skutków biznesowych.
---

# Subskrypcja zdarzeń

Przeczytaj [konwencje](../../../api/AGENTS.md), kontrakt zdarzenia i [InProcessEventBus](../../../api/src/Platform/OpenNexus.Platform.Events/InProcessEventBus.cs).

- Publikowany kontrakt należy do publicznego `Contracts` właściciela zdarzenia; przenieś go do osobnej biblioteki, jeśli ma go konsumować inny moduł. Nie referencjonuj implementacji modułu wydającego zdarzenie.
- Zaimplementuj `IEventHandler<TEvent>.HandleAsync(TEvent, CancellationToken)` w `Subscribers` i zarejestruj `AddScoped<IEventHandler<TEvent>, ...>` w module.
- Obecny bus wykonuje handlery sekwencyjnie w scope żądania, a wyjątek przerywa dalsze dostarczanie. Nie ma utrwalania, retry, deduplikacji ani gwarancji dostawy; publikacja po `SaveChanges` nie cofa zapisu, gdy handler zawiedzie.
- W scope HTTP tenant zdarzenia musi zgadzać się z tenantem operacji. Przy przyszłym konsumencie w tle nie ma podpisanego użytkownika ani działającego `HttpTenantContext`: potrzebny jest jawny, zaufany tenantowy scope konsumenta. Nie używaj globalnego mutowalnego tenanta lub ignorowania filtrów.
- Dla płatności, zamówień, powiadomień wymagających gwarancji lub wywołań zewnętrznych uwzględnij Transactional Outbox i idempotencję przed uznaniem obsługi za niezawodną. Sam kontener RabbitMQ nie zapewnia integracji transportu.
- Nie umieszczaj sekretów ani całych encji z danymi osobowymi w zdarzeniu, jeśli wystarczą identyfikatory i potrzebne wartości.

Testuj obserwowalny efekt handlera, prawidłowy tenant i zachowanie po błędzie. Dla trwałego transportu dodaj także test duplikatu i powtórnego dostarczenia.
