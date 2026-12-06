---
name: crm-create-integration
description: Dodaj integrację modułu OpenNexus z usługą zewnętrzną, webhookiem, cache lub transportem, uwzględniając konfigurację i niezawodność.
---

# Integracje

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację integracji i kontrakt dostawcy. Sprawdź bieżący kod: kontenery Redis/RabbitMQ nie oznaczają istniejących klientów, cache ani transportu zdarzeń.

- Umieść kontrakt integracji u właściwego właściciela, a implementację dostawcy za tym kontraktem. Zarejestruj zależności w module lub platformie zgodnie z jej odpowiedzialnością; nie wiąż logiki domenowej z klientem dostawcy.
- Określ zakres danych, mapowanie identyfikatorów i zaufane źródło tenanta. Konfiguracje i klucze cache firmowe muszą być rozdzielone przez TenantId; nie ufaj firmie wskazanej w zewnętrznym payloadzie bez weryfikacji powiązania.
- Konfigurację modeluj jawnie. Sekrety odczytuj z konfiguracji środowiska lub user secrets; nie umieszczaj rzeczywistych kluczy w przykładach, logach i zdarzeniach. Nowe wersje pakietów trafiają do `Directory.Packages.props`.
- Dla HTTP ustaw timeout i obsługę anulowania. Retry ogranicz do błędów przejściowych i operacji bezpiecznych do powtórzenia; zapis zewnętrzny wymaga klucza idempotencji lub innej gwarancji przeciw duplikacji.
- Webhook weryfikuje autentyczność zgodnie z kontraktem dostawcy, duplikaty oraz aktualność wiadomości, jeśli protokół ją określa. Nie wyłączaj walidacji podpisu, aby uprościć lokalny test.
- Oddziel powodzenie lokalnego zapisu od dostarczenia do usługi zewnętrznej. Dla wymaganej niezawodności uwzględnij Outbox i stan dostawy. InProcessEventBus nie zapewnia tych właściwości.
- Testy powinny korzystać z lokalnego stubu lub właściwego kontenera. Operacje w prawdziwych systemach wykonuj wyłącznie w zakresie zlecenia; sama specyfikacja integracji nie upoważnia do wysyłania danych.

Sprawdź poprawny przebieg, timeout, odmowę dostępu, niepoprawne dane, ponowienie i izolację konfiguracji tenantów. Uzupełnij instrukcję konfiguracji oraz lokalny Compose tylko wtedy, gdy ta integracja wymaga zmiany środowiska.
