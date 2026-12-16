# Only add the disposable co-tenant simulation, never on the operator's host.
cp "$4"/{demo.crt,demo.key} .
sed -i 's/ip.crt,ip.key/ip.crt,ip.key,demo.crt,demo.key/' kustomization.yaml
sed -i '/^    spec:$/a\      securityContext:\n        sysctls: [{name: net.ipv4.ip_unprivileged_port_start, value: "443"}]' patch.yaml
sed 's|include /tmp/\*.inc|include /edge/staging.inc|' "$operator/../../ci/edge/nginx.conf" > nginx.conf
