---
name: crm-create-permission
description: Dodaj lub zmień uprawnienia OpenNexus oraz ich egzekwowanie na API i powiązania z rolami bez osłabiania izolacji firm.
---

# Uprawnienia

Przeczytaj [konwencje](../../../api/AGENTS.md), specyfikację oraz [SecurityExtensions](../../../api/src/Platform/OpenNexus.Platform.Security/SecurityExtensions.cs).

- Używaj stabilnych nazw `<module>.<operation>`, np. `customers.read`. Stałe i publiczną listę uprawnień umieść w `Permissions` właściciela modułu.
- Rejestruj nazwy i polityki przez `services.AddPermissions(...)` w `RegisterServices` modułu. Wspólny katalog jest źródłem dostępnych uprawnień, a Owner otrzymuje cały katalog. Mechanizm wymaga zweryfikowanego użytkownika, poprawnego tenanta oraz aktywnego członkostwa i uprawnienia z ról w bazie Directory.
- Dodaj `RequireAuthorization(<uprawnienie>)` do każdej chronionej operacji. Nie uznawaj samego fallback policy za kontrolę uprawnienia lub tenanta.
- Serwer pozostaje miejscem egzekwowania dostępu; ukrycie przycisku w UI nie zastępuje polityki API. Uprawnienie do modułu nie zwalnia z kontroli właściciela rekordu.
- Dostawca tożsamości zarządza logowaniem; profile, członkostwa i role należą do Directory. Claimy `permission` i `role` nie nadają dostępu. Zmiana praw musi być widoczna przy następnym żądaniu z tym samym tokenem.
- Domyślna i fallback polityka wymagają aktywnego członkostwa. `SecurityPolicies.AuthenticatedIdentity` służy wyłącznie jawnym operacjom tożsamości, własnego profilu/listy firm i bootstrapu z dodatkową kontrolą. Nie stosuj jej do danych biznesowych.
- Provisioning administrator z konfiguracji może tworzyć i przywracać firmy, ale nie ma automatycznego dostępu do ich danych. Zachowuj ochronę ostatniego Owner i zakaz nadawania szerszych praw niż własne.
- Nie zmieniaj mapowania claimów, walidacji podpisu, issuer/audience ani źródła tenanta przy okazji dopisania uprawnienia.

Sprawdź token bez uwierzytelnienia (401), token bez uprawnienia z bazy (403), brak/niepoprawny tenant (403), poprawne uprawnienie oraz dane obcej firmy. Dodaj przypadek claimu permission bez członkostwa i odwołania roli dla istniejącego JWT. Test powinien używać faktycznej walidacji podpisanego JWT jak istniejący `ApiFixture`.
