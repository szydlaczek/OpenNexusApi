---
name: crm-create-search
description: Dodaj wyszukiwanie lub indeksowanie danych OpenNexus, uwzględniając kontrakt dostawcy, uprawnienia i izolację tenantów w wynikach.
---

# Wyszukiwanie i indeksowanie

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację i [aktualny plan platformy](../../../api/specs/platform-foundation.md).

- Sprawdź wymagany tryb wyszukiwania: istniejący filtr Customers wykonuje wyszukiwanie fragmentu nazwy/emaila w PostgreSQL. `ISearchProvider`, rejestr definicji, OpenSearch i wyszukiwanie wektorowe nie są jeszcze zaimplementowane.
- Przy rozszerzeniu pojedynczej listy pozostań w jej slice i zakresie. Wspólny silnik dodawaj, gdy zadanie go wymaga; oddziel kontrakt dostawcy od jego implementacji i od definicji wyszukiwania modułu.
- Zdefiniuj dokument indeksu, identyfikator encji, TenantId, dozwolone pola i wymagane uprawnienia. Nie indeksuj danych wrażliwych bez potrzeby ani całego JSONB z założeniem, że wszystkie pola są publiczne.
- Egzekwuj tenant i uprawnienia przed paginacją, liczeniem wyników, agregacjami, sugestiami i fragmentami trafień. Filtr po pobraniu strony z globalnego indeksu nie zapewnia izolacji; identyfikator tenanta pochodzi z zaufanego kontekstu.
- Dla asynchronicznego indeksowania opisz aktualizację, usuwanie, odbudowę i zachowanie przy opóźnieniu lub awarii dostawcy. Niezawodne indeksowanie po zmianie danych wymaga trwałego zdarzenia/Outbox.
- Jeśli wynik prowadzi do rekordu, jego API ponownie weryfikuje dostęp. Klucze cache wyszukiwania muszą uwzględniać tenant i kontekst uprawnień.

Sprawdź izolację dwóch firm i użytkowników z różnymi uprawnieniami, także w total count i sugestiach. Weryfikuj aktualizacje i usuwanie dokumentów oraz zachowanie po awarii, jeśli dostawca jest częścią implementacji. Nie deklaruj wyszukiwania full-text lub wektorowego na podstawie samego filtra SQL.
