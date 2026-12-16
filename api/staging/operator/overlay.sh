# Inside the renderer's private directory. No credentials in ConfigMaps or argv.
login=$(cat "$4/owner")
[[ $login =~ ^[a-z][a-z0-9-]{2,30}$ && $login != service-account-bootstrap ]]
for id in tenant owner provisioner; do cat /proc/sys/kernel/random/uuid > "$work/$id"; done
for key in password secret; do openssl rand -hex 32 > "$work/$key"; done
jq --arg login "$login" --arg tenant "$(cat "$work/tenant")" --arg owner "$(cat "$work/owner")" \
   --arg provisioner "$(cat "$work/provisioner")" --rawfile password "$work/password" \
   --rawfile secret "$work/secret" -f "$operator/realm.jq" opennexus-realm.json > "$work/realm.json"
cp "$work/realm.json" opennexus-realm.json
cp "$operator"/{patch.yaml,staging.inc,nginx.conf,routes.yaml} .
# Keep the public listener key outside Kubernetes. API and provisioner resolve
# their exact issuer to the pod-local TLS proxy, including during first boot.
openssl req -x509 -newkey rsa:3072 -nodes -days 365 -subj "/CN=$domain" \
    -addext "subjectAltName=DNS:$domain" -keyout internal.key -out internal.crt 2>/dev/null
cp internal.crt "$work/internal.crt"
cat internal.crt >> ca-bundle.crt
sed -i "s/CRM_HOST/$domain/g" staging.inc patch.yaml
sed -i '/^resources:/a\  - routes.yaml
/^secretGenerator:/a\  - name: edge-tls\n    files: [internal.crt,internal.key]\n  - name: initial-realm\n    files: [opennexus-realm.json]
/^configMapGenerator:/a\  - name: edge\n    files: [nginx.conf,staging.inc]
/^  - name: identity-settings/,+2{ /files: \[opennexus-realm.json\]/d; }
' kustomization.yaml
sed -i 's/configMap: {name: identity-settings}/secret: {secretName: initial-realm}/; /JAVA_OPTS_KC_HEAP/a\            - {name: KC_PROXY_HEADERS, value: xforwarded}' identity-patch.yaml
cat >> kustomization.yaml <<'YAML'
  - path: patch.yaml
  - target: {kind: PersistentVolumeClaim}
    patch: |-
      - op: add
        path: /spec/storageClassName
        value: local-path
YAML
# Resolve immutable upstream indexes. Application images must already be imported locally.
sed -i 's/newTag: 17-alpine/digest: sha256:af0fdbc877fc571fd90e131fc083cd84b6ab35e2123a34192592c016cffb8428/;
s/newTag: 4-management-alpine/digest: sha256:edcee80e7b2a6c010fcd8b243e3b70b92fa1f2785abcaac73d54cee3f2028d3b/;
s/newTag: 26.4.7/digest: sha256:9409c59bdfb65dbffa20b11e6f18b8abb9281d480c7ca402f51ed3d5977e6007/' kustomization.yaml
sed -i 's/imagePullPolicy: Never/imagePullPolicy: IfNotPresent/' ../base/{postgres,broker,migrate,identity}.yaml
# Reserve the namespace separately. A provisioning pod must never match the API selector.
sed -i '/namespace.yaml/d' ../base/kustomization.yaml
sed -i 's/values: \[api,/values: [provision, api,/' ../base/network.yaml
sed -i 's/values: \[migrate,/values: [provision, migrate,/' dns.yaml
sed -i 's/{matchLabels: {app: api}}/{matchExpressions: [{key: app, operator: In, values: [api, provision]}]}/g' routes.yaml
cat >> kustomization.yaml <<'YAML'
  - target: {kind: Service, name: api}
    patch: |-
      - op: add
        path: /spec/ports/-
        value: {name: edge, port: 443, targetPort: 443}
      - op: add
        path: /spec/ports/0/name
        value: internal
YAML
