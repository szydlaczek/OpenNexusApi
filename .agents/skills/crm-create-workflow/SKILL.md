---
name: crm-create-workflow
description: Implementuj proces biznesowy lub workflow OpenNexus z jawnymi przejściami stanów, autoryzacją i trwałymi skutkami odpowiednimi do wymagań.
---

# Procesy i workflow

Przeczytaj [konwencje](../../../api/AGENTS.md) i specyfikację procesu. Wspólny silnik workflow nie jest jeszcze częścią platformy.

- Opisz stany, dozwolone przejścia, warunki, aktora i uprawnienie dla każdego przejścia. Rozróżnij workflow jednego modułu od potrzeby wspólnego silnika konfigurowalnych procesów.
- Logikę przejść umieść u właściciela procesu; nie rozpraszaj reguł między UI, kontrolerami innych modułów i subskrybentami. Nie dopuszczaj dowolnego ustawienia stanu przez ogólny DTO, jeśli omijałoby reguły procesu.
- Zapis stanu, historię potrzebną zadaniu i zlecenie trwałych skutków biznesowych wykonuj atomowo, jeśli wymagają tego reguły. Dla efektów poza transakcją użyj Outbox/idempotencji lub jawnie opisz i obsłuż częściowe niepowodzenie.
- Uwzględnij równoległe próby wykonania przejścia. Obecny concurrency token TenantId nie zapobiega konfliktom dwóch użytkowników tej samej firmy; wymagane wersjonowanie lub warunek stanu dodaj osobno.
- Dane procesu, timery i powiązania należą do jednego tenanta. Zadania w tle wymagają tenantowego scope niezależnego od HttpContext i trwałego planowania, jeśli mają przetrwać restart.
- Powtórzenie komendy, dostarczenie zdarzenia drugi raz i restart procesu nie mogą tworzyć niezamierzonych wielokrotnych skutków.

Testy wynikają z tabeli przejść: poprawna ścieżka, niedozwolony stan, brak uprawnienia, obcy tenant, równoległe wykonanie i ponowienie, jeśli dotyczy. Nie twórz edytora ani ogólnego silnika workflow jako niejawnego rozszerzenia pojedynczej zmiany statusu.
