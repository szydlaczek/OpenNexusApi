# Rozwijanie OpenNexus przez agentów AI

> Current delivery foundation: [Audit and reliable events](audit-reliable-events.md) adds persistent audit and PostgreSQL-backed Wolverine Outbox/Inbox over RabbitMQ. Earlier exclusions below describe the original scope. Redis caching remains unimplemented.


## Cel i zakres

Zapewnić agentom wspólny sposób specyfikowania, implementowania i sprawdzania funkcjonalności modularnego CRM, zgodnie z koncepcją z PDF. Ta zmiana dodaje instrukcje, skille i szablon dokumentu; nie implementuje nowych modułów ani przyszłych silników platformy.

## Organizacja instrukcji

- `AGENTS.md` w głównym katalogu repozytorium kieruje do backendu i katalogu skilli.
- `api/AGENTS.md` zawiera wspólne konwencje, aktualny stan platformy, reguły bezpieczeństwa i dobór skilla.
- `.agents/skills/<nazwa>/SKILL.md` zawiera frontmatter `name`/`description` oraz instrukcje dla konkretnego rodzaju zadania. Repozytorium przechowuje jedną wersję każdego skilla, bez kopii w katalogach użytkownika i bez dodatkowego katalogu `.ai/skills`.
- `api/specs/_template.md` jest szablonem specyfikacji funkcjonalności. Dokumenty robocze zapisujemy w `api/specs/<nazwa>.md`.

Skille należą do projektu i są przeznaczone do wspólnego użycia przez agentów. Jeśli środowisko nie odkrywa ich automatycznie, agent korzysta z odnośników w `AGENTS.md`. Nie zakładamy instalacji konkretnej aplikacji AI ani globalnych skilli użytkownika.

## Katalog

| Skill | Odpowiedzialność |
| --- | --- |
| `crm-create-spec` | Cel, kontrakty, ryzyka, kryteria akceptacji i plan weryfikacji |
| `crm-ddd` | Contexts, aggregates, invariants and CQRS through Wolverine with FluentValidation middleware |
| `crm-wolverine` | Typed inline invocation, convention-based handlers, discovery, authorization/validation middleware and scoped DI |
| `crm-create-module` | Granice modułu, rejestracja, konfiguracja, schema i kontrakty |
| `crm-create-entity` | Encje firmowe, relacje, JSONB, indeksy i migracje EF Core |
| `crm-create-crud` | Minimal API, DTO, walidacja, paginacja i polityki dostępu |
| `crm-create-permission` | Jawne uprawnienia, powiązanie z rolami i testy odmowy dostępu |
| `crm-create-subscriber` | Obsługa zdarzeń, kontekst tenanta i niezawodność dostawy |
| `crm-create-search` | Kontrakty wyszukiwania, indeksowanie, uprawnienia i izolacja wyników |
| `crm-create-workflow` | Przejścia stanów, trwałość, idempotencja i skutki uboczne |
| `crm-create-integration` | Kontrakty systemów zewnętrznych, sekrety, retry i webhooki |
| `crm-create-page` | Strony Angular dopasowane do faktycznego frontendu i API |
| `crm-create-widget` | Rozszerzenia UI przez jawne sloty i publiczne kontrakty |
| `crm-create-tests` | Testy domeny, API, tenantów, kontraktów i granic zależności |
| `crm-review` | Przegląd oparty na kodzie, wymaganiach i dowodach weryfikacji |

## Zasady wykonania

Agent odczytuje wspólne konwencje i tylko potrzebne skille. Przy dodawaniu funkcjonalności przygotowuje lub aktualizuje specyfikację, implementuje uzgodniony zakres i weryfikuje kryteria akceptacji. Zwykła poprawka dokumentacji nie wymaga uruchamiania bazy ani pełnego zestawu testów API.

Brakujący mechanizm platformy musi być nazwany w specyfikacji. Przykładowo skill wyszukiwania nie oznacza gotowego `ISearchProvider`, a skill strony nie oznacza istniejącej aplikacji Angular. Agent najpierw sprawdza aktualny kod, a następnie realizuje wymagany zakres fundamentu lub dokumentuje zależność poza zakresem.

Nie używamy jeszcze narzędzia OpenSpec ani własnych szablonów `dotnet new crm-*`. Dokumenty Markdown i istniejące projekty są bieżącym źródłem konwencji; ewentualne generatory wymagają osobnej implementacji.

## Kryteria akceptacji

- Dostępnych jest 15 skilli w języku angielskim: obszary z PDF oraz modelowanie DDD i wykonywanie CQRS przez Wolverine z middleware walidacji.
- Nazwy katalogów i frontmatter są zgodne; każdy opis wskazuje zastosowanie skilla.
- Katalog w `api/AGENTS.md` prowadzi do wszystkich skilli, a ich lokalne odnośniki wskazują istniejące pliki.
- Instrukcje odnoszą się do rzeczywistych interfejsów, struktury i poleceń projektu.
- Izolacja tenantów, uprawnienia oraz ograniczenia InProcessEventBus są uwzględnione w odpowiednich workflow.
- Istnieje szablon ze sprawdzalnymi kryteriami oraz planem testów, migracji i zależności.
- Weryfikacja obejmuje format YAML, unikalność nazw, powiązania katalogu oraz odnośniki; nie zmienia działania aplikacji.
