# Lokalna infrastruktura przy uruchamianiu z Visual Studio

> Current delivery foundation: [Audit and reliable events](audit-reliable-events.md) adds persistent audit and PostgreSQL-backed Wolverine Outbox/Inbox over RabbitMQ. Earlier exclusions below describe the original scope. Redis caching remains unimplemented.


## Zakres

Standardowy profil uruchomienia hosta (`http`) w Visual Studio i `dotnet run` uruchamia PostgreSQL, Redis i RabbitMQ przez Docker Compose przed startem API. Mechanizm działa wyłącznie w Development, po jawnym włączeniu przez profil uruchomienia. Samo otwarcie solution nie tworzy kontenerów.

## Kryteria akceptacji

- F5 na profilu `http` uruchamia trzy usługi oraz czeka na ich healthchecki.
- Przy wyłączonym silniku na Windows uruchamiany jest zainstalowany Docker Desktop; uruchomienie ma ograniczony czas oczekiwania.
- Ponowne uruchomienie API wykorzystuje działające kontenery i trwałe wolumeny.
- Porty zależności są publikowane wyłącznie na `127.0.0.1`; RabbitMQ ma lokalne konto deweloperskie.
- Profil `http (bez Dockera)` uruchamia API bez automatycznego zarządzania kontenerami.
- Zwykła kompilacja, testy i uruchomienie poza Development nie uruchamiają infrastruktury.
- Błąd startu zależności przerywa start API z czytelnym komunikatem.
- README opisuje profile, porty, poświadczenia deweloperskie i ręczne zatrzymanie kontenerów.

## Granice zmiany

Ta zmiana przygotowuje kontenery i konfigurację połączeń. Cache Redis oraz transport zdarzeń RabbitMQ będą integrowane w kolejnych etapach; aplikacja nadal korzysta z InProcessEventBus. Migracje bazy pozostają jawnym krokiem EF CLI, zgodnie ze specyfikacją fundamentu.

## Development API reference

Both local launch profiles serve a read-only [Swagger UI](http://localhost:5080/swagger). The host serves the UI assets locally and uses the existing ASP.NET Core OpenAPI document at `/openapi/v1.json`. Only Development maps the two anonymous documentation routes. Business authorization and technical route exclusions stay unchanged.

Verify that every described API method and path appears in the document, that the viewer loads it without external requests, and that authorization persistence and request submission are disabled. Check that Staging and Production register no documentation endpoints.
