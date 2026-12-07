---
name: crm-create-tests
description: Dodaj testy zachowania i granic architektury OpenNexus, w szczególności API, migracji, uprawnień oraz izolacji odczytów i zapisów tenantów.
---

# Testy funkcjonalności

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację i [ApiFixture](../../../api/tests/OpenNexusApi.Tests/Infrastructure/ApiFixture.cs). Dobierz testy do zmienianego zachowania oraz ryzyka.

- Testy znajdują się w `api/tests/OpenNexusApi.Tests`. Reguły domenowe testuj jednostkowo, a SQL, migracje, JSONB i izolację persistence na rzeczywistym PostgreSQL przez Testcontainers.
- Fabryki i metody agregatów muszą chronić reguły bez FluentValidation/HTTP. Sprawdź również bezpośredni `ISender.Send`: brak tożsamości/uprawnienia i niepoprawne dane nie mogą uruchomić zapisu. Nie wywołuj handlera bezpośrednio jako dowodu działania pipeline'u.
- Fixture API korzysta z `WebApplicationFactory<Program>`, podpisanych JWT i chwilowego kontenera. Rozszerz fixture o nowy DbContext i jego migracje, jeżeli dodajesz moduł. Nie używaj lokalnej bazy Compose do testów automatycznych.
- Sprawdź kryteria akceptacji: poprawny wynik, istotne błędy, brak uwierzytelnienia i uprawnienia. Dla encji firmowej użyj co najmniej dwóch tenantów i weryfikuj odczyt, listę oraz zapisy, również próbę nadpisania TenantId w danych wejściowych.
- Zmiana zabezpieczeń persistence wymaga próby zapisu odłączonej encji z ID rekordu innej firmy i tenantem atakującego, aby sprawdzić warunek SQL zamiast wyłącznie filtra odczytu. Dodaj przypadki kluczy obcych dla nowych relacji firmowych.
- Nie zastępuj rzeczywistej walidacji JWT testowym obejściem autoryzacji w testach zabezpieczeń. Tło nie ma HttpContext; jego tenantowy scope testuj osobno, gdy powstanie.
- Testy architektury analizują ProjectReference i faktyczne referencje assembly Domain. Domain dopuszcza wyłącznie BCL i wspólny kernel, implementacja modułu Platform i własny Domain. Wprowadzając biblioteki kontraktów zachowaj zakaz zależności do implementacji innych modułów.
- Weryfikuj zachowanie, nie identyczny kod, nazwy metod czy treść komentarzy. Zmiany dokumentacji i skilli wymagają kontroli formatu/odnośników, bez sztucznych testów aplikacji.

Polecenia z katalogu `api`:

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

Dla pracy nad konkretnym przypadkiem używaj `--filter` i pełnej nazwy testu. Raportuj faktycznie wykonane sprawdzenia, ich wynik oraz kontrole niewykonane z przyczyn środowiskowych; nie uznawaj braku Dockera za zaliczony test.
