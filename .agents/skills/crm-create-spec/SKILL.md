---
name: crm-create-spec
description: Przygotuj lub doprecyzuj specyfikację funkcjonalności OpenNexus, jej kontrakty i kryteria akceptacji przed implementacją.
---

# Specyfikacja funkcjonalności

Przeczytaj [konwencje](../../../api/AGENTS.md), zadanie użytkownika i dokumenty związane ze zmienianym obszarem. Użyj [szablonu](../../../api/specs/_template.md) jako punktu wyjścia; pomiń sekcje nieistotne dla zadania.

- Zapisz dokument w `api/specs/<nazwa-funkcjonalnosci>.md` albo rozszerz istniejącą specyfikację tego samego zachowania.
- Zdefiniuj moduł odpowiedzialny za zmianę, wejścia i wyniki, reguły biznesowe, polityki dostępu oraz izolację firmy. Dla zmiany istniejącego zachowania opisz zgodność z jego odbiorcami.
- Opisz kontekst domenowy, agregaty i niezmienniki oraz granicę transakcji dla reguł przekrojowych. Korzystaj z [crm-ddd](../crm-ddd/SKILL.md); komendy/zapytania przechodzą przez pipeline autoryzacji i FluentValidation.
- Sprawdź kod przed wskazaniem zależności: bieżący wzorzec to Customers; frontend, wyszukiwarka, Outbox i workflow wymagają osobnych fundamentów. Wyodrębnij wymagania, założenia i elementy poza zakresem.
- Kryteria mają określać wynik obserwowalny przez użytkownika lub klienta API. Dla dostępu do danych firmowych obejmij odmowę dostępu i izolację także przy zapisie; przypisz sposób sprawdzenia każdego kryterium.
- Wyjaśnij migrację i konfigurację, jeśli są potrzebne. Nie deklaruj gotowej integracji ani testów, które jeszcze nie istnieją.

Oddaj specyfikację ze wskazaniem istotnych nierozstrzygniętych kwestii. Samo zlecenie przygotowania specyfikacji nie oznacza zlecenia implementacji.
