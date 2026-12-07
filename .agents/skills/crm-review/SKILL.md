---
name: crm-review
description: Przeprowadź przegląd zmian OpenNexus pod kątem zgodności z wymaganiami, granic modułów, izolacji tenantów i realnych regresji.
---

# Review zmian

Przeczytaj [konwencje](../../../api/AGENTS.md), zakres zadania, specyfikację i zmieniony kod z potrzebnym kontekstem. Zlecenie samego review nie obejmuje poprawek, chyba że użytkownik również je zlecił.

- Porównaj wynik z kryteriami akceptacji, zachowaniem odbiorców API i deklarowanymi wynikami testów. Oddziel brakujący element zleconego zakresu od zaplanowanej przyszłej funkcji.
- Sprawdź kierunki zależności platformy i modułów, rejestrację `IModule` oraz granice kontraktów. Istniejący test referencji nie dowodzi wszystkich granic na poziomie typów i wykonania.
- Sprawdź granice Domain i reguły agregatów według [crm-ddd](../crm-ddd/SKILL.md). Samo przeniesienie kodu z endpointu do handlera nie wystarcza: domena chroni niezmienniki, a handler zapewnia transakcję i aktualne fakty.
- Zweryfikuj deklarację dostępu żądań i walidatory pipeline'u. Publiczne endpointy biznesowe używają ISender, a handlery nie zwracają HTTP IResult. Zachowaj scoped lifetime i działanie walidacji poza HTTP.
- Prześledź źródło tenanta przez odczyt i zapis, filtr EF, concurrency token, DTO, klucze obce i uprawnienia endpointów. Uwzględnij również total count, cache, indeks wyszukiwania i zadania w tle, jeśli zostały zmienione.
- Sprawdź migracje, zgodność klientów, błędy walidacji, paginację i możliwość utraty danych. Nie traktuj `TenantId` concurrency token jako ochrony przed wszystkimi konfliktami edycji.
- Dla zdarzeń i integracji ustal moment zapisu oraz publikacji, skutki błędu, powtórzenia i restartu. Redis/RabbitMQ w Compose ani interfejs handlera nie dowodzą trwałego dostarczania.
- Oceń testy na podstawie obserwowalnych zachowań i scenariuszy odmowy dostępu. Uruchom odpowiednie istniejące kontrole, jeśli pozwala na to środowisko; wskaż ich rzeczywisty zakres.

Raportuj potwierdzone problemy w kolejności skutków: lokalizacja, konkretny warunek wyzwalający, wynik i propozycja naprawy. Nie zamieniaj preferencji stylu w błędy funkcjonalne. Jeśli nie znalazłeś problemów, napisz to wprost wraz z zakresem weryfikacji i istotną niewiadomą, jeśli występuje.
