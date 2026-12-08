# OpenNexus: instrukcje dla agentów AI

Backend znajduje się w `api/`. Przed jego zmianą przeczytaj [api/AGENTS.md](api/AGENTS.md); polecenia .NET i Docker Compose wykonuj z katalogu `api`.

Przed planowaniem zadania przeczytaj [ROADMAP.md](ROADMAP.md), wspólny plan i bieżący stan projektu. Aktualizuj go w tej samej zmianie co realizowane zadanie: status, pozostały zakres, wyniki weryfikacji i punkt wznowienia. Zachowuj stałe identyfikatory zadań, odróżniaj gotowe MVP od rozszerzeń i nie oznaczaj nieukończonej pracy jako gotowej. Sam zapis w planie nie rozpoczyna implementacji. ROADMAP.md utrzymuj w języku angielskim.

Skille projektowe znajdują się w [.agents/skills](.agents/skills). Wybierz właściwy skill z katalogu w [api/AGENTS.md](api/AGENTS.md) i przeczytaj jego `SKILL.md` przed wykonaniem zadania. Ładuj tylko instrukcje związane z zadaniem. Agenty bez mechanizmu odkrywania skilli mogą odczytać te same pliki bezpośrednio.

Dla nowej funkcjonalności przygotuj specyfikację w `api/specs/` na podstawie [szablonu](api/specs/_template.md). Implementuj i weryfikuj uzgodniony zakres; istnienie skilla nie oznacza, że odpowiadający mu silnik platformy jest już dostępny.

Stan platformy i zasady pracy opisują [specyfikacja fundamentu](api/specs/platform-foundation.md) oraz [specyfikacja rozwoju przez AI](api/specs/ai-development.md).

Dla modelowania i implementacji logiki biznesowej stosuj [crm-ddd](.agents/skills/crm-ddd/SKILL.md) i [crm-wolverine](.agents/skills/crm-wolverine/SKILL.md): osobne domeny modułów, agregaty i niezmienniki, komendy/zapytania przez Wolverine oraz autoryzacja i FluentValidation w middleware. README repozytorium i backendu utrzymuj w języku angielskim.

Write and maintain all project skills in English, including YAML descriptions, headings, instructions, examples and any supporting resources. This applies to both new skills and updates to existing skills.
