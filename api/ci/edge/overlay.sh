# Sourced in the private lab render only. No users or edge keys in the staging overlay.
cp "$WEB_LAB"/{ip.crt,ip.key,demo.crt,demo.key,web-realm.json} .
cat "$WEB_LAB/tls.crt" >> ca-bundle.crt
cp "$edge"/{nginx.conf,staging.inc,patch.yaml,identity.yaml,routes.yaml} .
jq -e '.realm == "web"' web-realm.json >/dev/null
subject=$(jq -er '.users[] | select(.serviceAccountClientId=="bootstrap").id' web-realm.json)
[[ $subject =~ ^[0-9a-f-]{36}$ ]]
echo '{"enabled":true,"realm":"web","clientId":"web"}' > staging.json
sed -i '/^resources:/a\  - routes.yaml
/^secretGenerator:/a\  - name: lab-tls\n    files: [ip.crt,ip.key,demo.crt,demo.key]\n  - name: lab-realm\n    files: [web-realm.json]
/^configMapGenerator:/a\  - name: edge\n    files: [nginx.conf,staging.inc]
/Authority=/s|https://opennexus.invalid/auth/realms/opennexus|https://127.0.0.1:18443/auth/realms/web|
/public-url=/s|https://opennexus.invalid|https://127.0.0.1:18443|' kustomization.yaml
printf 'Directory__ProvisioningAdministrators__0__Issuer=https://127.0.0.1:18443/auth/realms/web\nDirectory__ProvisioningAdministrators__0__Subject=%s\n' "$subject" >>runtime.env
printf '  - path: patch.yaml\n  - path: identity.yaml\n' >> kustomization.yaml
