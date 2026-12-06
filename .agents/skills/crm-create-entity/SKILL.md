---
name: crm-create-entity
description: Dodaj lub zmień encję OpenNexus, relacje, konfigurację EF Core i migracje PostgreSQL z zachowaniem izolacji tenantów.
---

# Encje i persistence

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację i [CustomersDbContext](../../../api/src/Modules/Customers/Persistence/CustomersDbContext.cs).

- Umieść encję w `Domain` właściciela modułu. Encja firmowa dziedziczy po `TenantEntity`, a kontekst po `TenantDbContext`. Dla danych globalnych jawnie uzasadnij odmienny model dostępu.
- W konfiguracji encji dodaj filtr `TenantId == CurrentTenantId`, `TenantId` jako concurrency token, klucz alternatywny `(TenantId, Id)` i ograniczenie odrzucające pusty tenant. Sama klasa bazowa nie konfiguruje filtra ani metadanych EF za moduł.
- Firmowe relacje w bazie wiąż przez `(TenantId, Id)`, aby klucz obcy nie pozwalał powiązać danych dwóch firm. Nie wprowadzaj nawigacji EF do encji z implementacji innego modułu.
- Ustal wymagane pola, długości, typy PostgreSQL i indeksy zgodnie z operacjami. Dane dynamiczne zapisuj w `jsonb`; obecny wzorzec używa `JsonDocument`. Nie traktuj magazynu JSONB jak gotowego systemu definicji i walidacji Custom Fields.
- Tenant i pola audytowe ustawiane są przez persistence, poza wejściowymi DTO. Nie omijaj `SaveChanges` przez surowy SQL ani `ExecuteUpdate`/`ExecuteDelete` bez osobnego zabezpieczenia i testów izolacji.

Migrację wygeneruj EF CLI z katalogu `api`, wskazując projekt modułu, host jako startup project i właściwy DbContext. Sprawdź wygenerowany SQL, ryzyko utraty danych oraz zgodność snapshotu. Przy pierwszym kontekście skonfiguruj osobny schemat historii migracji. Nie uruchamiaj automatycznie migracji na współdzielonej lub produkcyjnej bazie jako skutku generowania encji.

Weryfikacja persistence obejmuje PostgreSQL: zapis i odczyt, relacje między firmami, próbę podszycia się przez odłączoną encję oraz zastosowanie migracji. `TenantId` jako concurrency token chroni przed zapisem w obcej firmie; nie jest wersjonowaniem zmian między użytkownikami tej samej firmy.
