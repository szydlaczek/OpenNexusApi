# Nazwa funkcjonalności

Status: szkic
Moduł lub obszar: wpisz właściciela zmiany

## Cel i zachowanie

Opisz potrzebę użytkownika, zdarzenie wyzwalające oraz oczekiwany wynik. Oddziel wymagania zadania od przyjętych założeń.

## Zakres

Wymień zachowania objęte zmianą i istotne elementy odłożone na później. Nazwij zależności od brakujących mechanizmów platformy.

## Kontrakty i przebieg

Opisz endpointy lub punkty wejścia, DTO, wyniki i błędy. Dla workflow podaj dozwolone przejścia stanów. Dla zdarzeń określ właściciela kontraktu, moment publikacji i gwarancję dostawy. Dla UI uwzględnij stany ładowania, błędu i braku danych.

## Dane i bezpieczeństwo

Określ encje, schemat, relacje, indeksy i znaczenie Custom Fields. Opisz tenant ownership, uprawnienia, źródło tożsamości i zabezpieczenie odczytów oraz zapisów. Zaznacz dane wrażliwe i sposób ich przetwarzania, jeśli występują.

## Model domenowy i aplikacja

Określ bounded context, korzenie agregatów, value objects i niezmienniki. Rozdziel reguły pojedynczego agregatu od reguł wymagających aktualnych faktów oraz transakcji/blokady. Opisz komendy i zapytania Wolverine, typy odpowiedzi InvokeAsync, wymagania dostępu i walidatory FluentValidation w middleware. Domena pozostaje niezależna od HTTP, persistence i pipeline'u.

## Zależności i niezawodność

Opisz potrzebne komponenty platformy i usługi zewnętrzne. Dla operacji asynchronicznych określ idempotencję, retry, timeouty, kolejność i zachowanie po częściowym błędzie. Nie deklaruj gwarancji, których bieżący mechanizm nie zapewnia.

## Kryteria akceptacji i weryfikacja

Zastąp poniższe przykłady kryteriami właściwymi dla zadania. Każde kryterium ma obserwowalny wynik i wskazuje test lub kontrolę ręczną.

| ID | Warunek i oczekiwany wynik | Sposób sprawdzenia |
| --- | --- | --- |
| AC-01 | Uprawniony użytkownik wykonuje opisaną operację i otrzymuje oczekiwany wynik | Test integracyjny lub kontrola właściwa dla zadania |
| AC-02 | Niepoprawne dane powodują wskazany błąd bez zmiany danych | Test walidacji |
| AC-03 | Firma B nie odczytuje ani nie zmienia danych firmy A | Test izolacji tenantów, jeśli dotyczy |
| AC-04 | Brak właściwego uprawnienia uniemożliwia operację | Test autoryzacji, jeśli dotyczy |

## Migracja, konfiguracja i zgodność

Opisz zmianę schematu, wymagane ustawienia, wpływ na istniejących klientów i sposób wdrożenia. Podaj strategię wycofania lub naprawy danych, jeśli zmiana jej wymaga. Migracje twórz i weryfikuj lokalnie; ich zastosowanie opisuj dla konkretnego środowiska.

## Wyniki realizacji

Po implementacji uzupełnij wyniki dla kryteriów, faktycznie wykonane polecenia/testy i pozostałe ograniczenia. Do tego czasu dokument pozostaje specyfikacją, a nie potwierdzeniem działania.
