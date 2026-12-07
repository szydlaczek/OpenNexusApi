---
name: crm-create-module
description: Utwórz nowy moduł biznesowy backendu OpenNexus z własną rejestracją, granicami danych i endpointami według modularnego monolitu.
---

# Moduł biznesowy

Przeczytaj [konwencje](../../../api/AGENTS.md) i specyfikację funkcji. Za wzorzec przyjmij [CustomersModule](../../../api/src/Modules/Customers/CustomersModule.cs), dopasowując zakres do potrzeb nowego modułu.

- Utwórz `api/src/Modules/<Nazwa>/OpenNexus.Modules.<Nazwa>.csproj`. Wykorzystaj ustawienia `Directory.Build.props` i centralne wersje pakietów; nie kopiuj pakietów niewymaganych przez moduł.
- Wydziel `Domain/OpenNexus.Modules.<Nazwa>.Domain.csproj`, referencjonujący wyłącznie `OpenNexus.Platform.Domain`. Wyklucz `Domain/**/*.cs` z kompilacji implementacji modułu i referencjonuj projekt Domain. Reguły modelowania opisuje [crm-ddd](../crm-ddd/SKILL.md).
- Publiczna, konkretna klasa `<Nazwa>Module` implementuje `IModule`, ma publiczny konstruktor bez parametrów i unikalne, stabilne `Id`. Wstrzykiwanie zależności odbywa się w rejestrowanych usługach.
- Zaimplementuj `RegisterServices(IServiceCollection, IConfiguration)` oraz `MapEndpoints(IEndpointRouteBuilder)`. Rejestruj DbContext, walidatory, polityki i subskrybentów w module.
- Stosuj katalogi `Domain`, `Features`, `Contracts`, `Permissions`, `Persistence`; dodatkowe katalogi dodawaj, kiedy mają implementację. Moduł z bazą ma własny schemat, historię migracji i healthcheck z tagiem `ready`.
- Dodaj projekt do `api/OpenNexusApi.slnx` i referencji hosta `api/src/Host/OpenNexusApi/OpenNexusApi.csproj`. Wykrywanie wymaga biblioteki `OpenNexus.Modules.*.dll` w wyjściu hosta; nie dopisuj modułu do `Program.cs`.
- Platforma nie zależy od nowego modułu. Do innego modułu nie dodawaj referencji na jego implementację; użyj publicznej, wydzielonej biblioteki kontraktów, jeśli zadanie wymaga współpracy. Test zależności dopuszcza Platform i własny Domain; przy wprowadzaniu bibliotek kontraktów rozszerz go precyzyjnie.
- Publiczne komendy/zapytania i handlery Mediator umieść w Features. Host generuje dispatcher z referencjonowanych projektów; rejestrację walidatorów i uprawnień utrzymuj w module. Mediator i handlery pozostają scoped.

Zweryfikuj wykrycie modułu, dostęp do endpointów i kryteria specyfikacji, w tym tenantów. Dla zmian encji, CRUD i uprawnień skorzystaj z odpowiednich instrukcji w katalogu skilli. Generator `dotnet new crm-module` nie jest jeszcze dostępny.
