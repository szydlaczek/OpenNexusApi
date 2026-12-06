---
name: crm-create-permission
description: Dodaj lub zmień uprawnienia OpenNexus oraz ich egzekwowanie na API i powiązania z rolami bez osłabiania izolacji firm.
---

# Uprawnienia

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację oraz [SecurityExtensions](../../../api/src/Platform/OpenNexus.Platform.Security/SecurityExtensions.cs).

- Używaj stabilnych nazw `<module>.<operation>`, np. `customers.read`. Stałe i publiczną listę uprawnień umieść w `Permissions` właściciela modułu.
- Rejestruj polityki przez istniejące `AuthorizationOptions.AddPermission` w `RegisterServices` modułu. Ten mechanizm wymaga podpisanego użytkownika, właściwego claimu `permission` i poprawnego `ITenantContext`.
- Dodaj `RequireAuthorization(<uprawnienie>)` do każdej chronionej operacji. Nie uznawaj samego fallback policy za kontrolę uprawnienia lub tenanta.
- Serwer pozostaje miejscem egzekwowania dostępu; ukrycie przycisku w UI nie zastępuje polityki API. Uprawnienie do modułu nie zwalnia z kontroli właściciela rekordu.
- Obecnie role i członkostwo firmy są zarządzane przez dostawcę tożsamości. Jeśli zadanie dotyczy ich lokalnego katalogu, najpierw opisz i zaimplementuj ten mechanizm; nie dodawaj stałego obejścia typu administrator ma dostęp do wszystkich tenantów.
- Nie zmieniaj mapowania claimów, walidacji podpisu, issuer/audience ani źródła tenanta przy okazji dopisania uprawnienia.

Sprawdź token bez uwierzytelnienia (401), podpisany token bez uprawnienia (403), brak/niepoprawny tenant (403), poprawne uprawnienie oraz dane obcej firmy. Test powinien używać faktycznej walidacji podpisanego JWT jak istniejący `ApiFixture`.
