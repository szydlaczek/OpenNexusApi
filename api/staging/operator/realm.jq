.clients[0].protocolMappers += [{
  name:"company",protocol:"openid-connect",protocolMapper:"oidc-hardcoded-claim-mapper",
  config:{"claim.name":"tenant_id","claim.value":$tenant,"jsonType.label":"String","access.token.claim":"true"}
}] |
.clients += [{
  clientId:"bootstrap",publicClient:false,serviceAccountsEnabled:true,standardFlowEnabled:false,
  directAccessGrantsEnabled:false,secret:($secret|rtrimstr("\n")),protocolMappers:.clients[0].protocolMappers
}] |
.users = [
  {id:$provisioner,username:"service-account-bootstrap",serviceAccountClientId:"bootstrap",enabled:true},
  {id:$owner,username:$login,enabled:true,requiredActions:["UPDATE_PASSWORD"],firstName:"Staging",lastName:"Owner",emailVerified:true,
   email:($login+"@example.invalid"),credentials:[{type:"password",value:($password|rtrimstr("\n")),temporary:true}]}
]
