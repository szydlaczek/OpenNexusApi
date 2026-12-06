---
name: crm-create-page
description: Utwórz lub rozszerz stronę Angular dla modułu OpenNexus, dopasowując formularze, listy i dostęp do rzeczywistego frontendu oraz API.
---

# Strona modułu

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację strony oraz istniejące instrukcje frontendu, jeśli aplikacja już powstała.

- W tej wersji repozytorium istnieje backend; nie ma jeszcze aplikacji Angular ani komponentów `CrudPage`, `CrudForm`, `PermissionGuard` i dynamicznego menu. Przed ich użyciem znajdź rzeczywistą implementację.
- Jeśli zadanie obejmuje utworzenie frontendu, uwzględnij jego fundament w specyfikacji i zastosuj wybrany stack. Jeśli dotyczy tylko backendu, ogranicz pracę do potrzebnego kontraktu strony/API i nie dodawaj aplikacji UI przy okazji.
- W istniejącej aplikacji wykorzystuj jej komponenty tabel, formularzy i mechanizm routingu zamiast budować drugi system. Konfigurację generycznego CRUD stosuj tylko wtedy, gdy platforma ma działający renderer i model definicji.
- Powiąż formularz z wejściowym DTO oraz walidacją API. Nie wysyłaj TenantId ani audytu jako edytowalnych pól. Definicje dynamicznych pól muszą pochodzić z faktycznego kontraktu; obecny JSONB nie jest takim kontraktem.
- Lista korzysta z paginacji, filtrowania i sortowania serwera. Opisz stany ładowania, błędu, braku wyników, braku dostępu i konfliktu aktualizacji, jeśli API go obsługuje.
- Kontroluj widoczność akcji według tych samych nazw uprawnień co backend, zachowując autoryzację po stronie API. Nie utrwalaj identyfikatora firmy z dowolnego formularza jako źródła bezpieczeństwa.
- Zachowuj dostępne etykiety, obsługę klawiatury i komunikaty błędów przy właściwych polach. Rejestruj trasę i menu zgodnie z istniejącym mechanizmem; nie zakładaj istnienia rejestru bez sprawdzenia kodu.

Zweryfikuj podstawowy scenariusz użytkownika, błędy walidacji, paginację i brak uprawnienia. Użyj testów UI dostępnych w projekcie; Playwright pozostaje planem do czasu dodania działającego frontendu i jego konfiguracji testowej.
