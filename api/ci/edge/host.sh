# Simulate the node's pre-existing nginx. No Docker-published ports.
mkdir -p "$WEB_LAB/host"/{conf.d,public}
cp "$WEB_LAB"/demo.{crt,key} "$WEB_LAB/host/"
sed "s|HOSTDIR|$WEB_LAB/host|g" ci/edge/nginx.conf > "$WEB_LAB/host/nginx.conf"
node_name=k3d-opennexus-lab-server-0
docker inspect "$node_name" -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' > "$WEB_LAB/ipv4"
tag=$(awk '$1=="image" && $2 ~ /opennexus\/web:/ {print $2}' "$work/pair/release.txt")
host_id=$(docker run -d --name crm-lab-host --network "container:$node_name" \
    --cap-drop ALL --security-opt no-new-privileges --user "$(id -u):$(id -g)" --read-only --tmpfs /tmp \
    -v "$WEB_LAB/host:$WEB_LAB/host:ro" -v "$WEB_LAB/host/public:$WEB_LAB/state:ro" \
    -v "$WEB_LAB/edge.crt:$WEB_LAB/edge.crt:ro" -v "$WEB_LAB/edge.key:$WEB_LAB/edge.key:ro" \
    --entrypoint nginx "$tag" -c "$WEB_LAB/host/nginx.conf" -g 'daemon off;')
docker exec "$host_id" nginx -t -c "$WEB_LAB/host/nginx.conf"
