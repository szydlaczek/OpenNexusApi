---
name: crm-create-widget
description: Dodaj widget lub rozszerzenie UI modułu OpenNexus przez jawny slot i kontrakt kontekstu, bez zależności od implementacji innego modułu.
---

# Widgety i rozszerzenia

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację rozszerzenia oraz kod docelowej strony i rejestru rozszerzeń, jeśli są dostępne.

- Frontend i silnik widget injection nie są jeszcze zaimplementowane. Nie deklaruj działającego slotu na podstawie samej nazwy z PDF, np. `customers.details.tabs`.
- Jeżeli zadanie obejmuje fundament rozszerzeń, zdefiniuj kontrakt slotu: nazwę, typ kontekstu, identyfikator rozszerzenia, kolejność i uprawnienia. Bez tego przygotuj potrzebny kontrakt lub specyfikację w zakresie zlecenia.
- W istniejącym silniku rejestruj rozszerzenie po stronie modułu, który je dostarcza. Przekazuj minimalny publiczny kontekst, np. identyfikator klienta; nie uzależniaj widgetu od prywatnych serwisów lub encji właściciela strony.
- Dodanie nowego slotu do strony jest jawnym rozszerzeniem jej publicznego API. Późniejsze moduły korzystające z tego slotu nie powinny modyfikować wnętrza strony przy każdym rozszerzeniu.
- Widoczność widgetu respektuje uprawnienia, a pobieranie danych nadal przechodzi przez chronione, tenantowe endpointy. Nie dołączaj poufnych danych do kontekstu dla niewidocznych rozszerzeń.
- Obsłuż brak zarejestrowanych rozszerzeń, brak danych oraz błąd pojedynczego widgetu tak, aby inne części strony działały zgodnie ze specyfikacją. Zdefiniuj deterministyczną kolejność i zachowanie przy powtórzonym identyfikatorze.

Sprawdź renderowanie w docelowym slocie, uprawnienia i dostęp do danych obcej firmy. Weryfikuj, że moduł dostarczający rozszerzenie nie wprowadza referencji do implementacji modułu gospodarza.
