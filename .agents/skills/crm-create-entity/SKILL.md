---
name: crm-create-entity
description: Dodaj lub zmień encję OpenNexus, relacje, konfigurację EF Core i migracje PostgreSQL z zachowaniem izolacji tenantów.
---

# Encje i persistence

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację i [CustomersDbContext](../../../api/src/Modules/Customers/Persistence/CustomersDbContext.cs).

- Umieść encję w osobnym projekcie Domain właściciela modułu, zgodnie z [crm-ddd](../crm-ddd/SKILL.md). Encja firmowa dziedziczy po `OpenNexus.Platform.Domain.TenantEntity`, a kontekst poza domeną po `TenantDbContext`. Dla danych globalnych jawnie uzasadnij odmienny model dostępu.
- Fabryki przyjmują tenant z zaufanego kontekstu aplikacji. Identyfikatory, audyt, flagi systemowe i kolekcje dzieci nie mają publicznych setterów. Walidacja żądania w FluentValidation nie zastępuje niezmienników agregatu.
- W konfiguracji encji dodaj filtr `TenantId == CurrentTenantId`, `TenantId` jako concurrency token, klucz alternatywny `(TenantId, Id)` i ograniczenie odrzucające pusty tenant. Sama klasa bazowa nie konfiguruje filtra ani metadanych EF za moduł.
- Firmowe relacje w bazie wiąż przez `(TenantId, Id)`, aby klucz obcy nie pozwalał powiązać danych dwóch firm. Nie wprowadzaj nawigacji EF do encji z implementacji innego modułu.
- Ustal wymagane pola, długości, typy PostgreSQL i indeksy zgodnie z operacjami. Dane dynamiczne zapisuj w `jsonb`; obecny wzorzec używa `JsonDocument`. Nie traktuj magazynu JSONB jak gotowego systemu definicji i walidacji Custom Fields.
- Tenant jest ustalany w aplikacji i przekazywany do fabryki; audit ustawia persistence przez metadane EF. DTO nie binduje encji. Mapuj prywatne pola i enumy tak, aby zachować istniejące kolumny. Nie omijaj `SaveChanges` przez surowy SQL ani `ExecuteUpdate`/`ExecuteDelete` bez osobnego zabezpieczenia i testów izolacji.

Migrację wygeneruj EF CLI z katalogu `api`, wskazując projekt modułu, host jako startup project i właściwy DbContext. Sprawdź wygenerowany SQL, ryzyko utraty danych oraz zgodność snapshotu. Przy pierwszym kontekście skonfiguruj osobny schemat historii migracji. Nie uruchamiaj automatycznie migracji na współdzielonej lub produkcyjnej bazie jako skutku generowania encji.

Weryfikacja persistence obejmuje PostgreSQL: zapis i odczyt, relacje między firmami, próbę podszycia się przez odłączoną encję oraz zastosowanie migracji. `TenantId` jako concurrency token chroni przed zapisem w obcej firmie; nie jest wersjonowaniem zmian między użytkownikami tej samej firmy.
