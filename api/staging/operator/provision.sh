# No Service matches this pod. Neither the API Deployment nor its Secrets contain provisioning grants.
k get deployment api -o json | jq --arg issuer "https://$domain/auth/realms/opennexus" --arg sub "$(cat "$private/provisioner")" '
    {apiVersion:"v1",kind:"Pod",metadata:{name:"provision",labels:{app:"provision"}},spec:.spec.template.spec}
    | .spec.restartPolicy="Never" | .spec.activeDeadlineSeconds=180
    | (.spec.containers[] | select(.name=="api").env) += [
        {name:"Directory__ProvisioningAdministrators__0__Issuer",value:$issuer},
        {name:"Directory__ProvisioningAdministrators__0__Subject",value:$sub}]' | k create -f -
k wait --for=condition=Ready pod/provision --timeout=120s || { k get pods; exit 1; }
directory_check() (
    kubectl --kubeconfig "$KUBECONFIG" --context "$context" -n "$lab" port-forward \
        --address 127.0.0.1 "$1" 18443:443 :8080 >"$private/forward" 2>&1 &
    pid=$!
    trap 'kill "$pid" 2>/dev/null || true; wait "$pid" || true' EXIT
    for i in {1..50}; do
        [[ $(grep -c '^Forwarding from' "$private/forward") == 2 ]] && break
        sleep .2
    done
    kill -0 "$pid"
    port=$(sed -n 's/^Forwarding from 127\.0\.0\.1:\([0-9]*\) -> 8080$/\1/p' "$private/forward")
    [[ $port =~ ^[0-9]+$ ]]
    python3 staging/operator/grant.py "$private" "$port" "$2" "$domain"
)
# Keycloak imports required actions independently of credential.temporary.
subject=$(cat "$private/owner")
[[ $subject =~ ^[0-9a-f-]{36}$ ]]
[[ $(k exec deployment/postgres -- psql -U postgres -d identity -XAtqc     "SELECT count(*) FROM user_required_action WHERE user_id='$subject' AND required_action='UPDATE_PASSWORD'") == 1 ]]
echo 'Owner password rotation required'
directory_check pod/provision create
k delete pod provision --timeout=60s
