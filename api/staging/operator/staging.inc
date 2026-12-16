server {
    listen 127.0.0.1:18443 ssl default_server;
    server_name 127.0.0.1;
    ssl_certificate /tls/ip.crt;
    ssl_certificate_key /tls/ip.key;
    if ($http_host != "127.0.0.1:18443") { return 400; }
    # No client-controlled forwarding headers. Never log callback URLs.
    proxy_pass_request_headers off;
    proxy_set_header Host 127.0.0.1:18443;
    proxy_set_header X-Forwarded-Host 127.0.0.1:18443;
    proxy_set_header X-Forwarded-Proto https;
    proxy_set_header X-Forwarded-Port 18443;
    proxy_set_header Content-Type $content_type;
    proxy_set_header Accept $http_accept;
    proxy_set_header Origin $http_origin;
    proxy_set_header Cookie $auth_cookie;
    proxy_set_header Authorization $api_auth;
    set $auth_cookie "";
    set $api_auth "";
    location /api/ {
        set $api_auth $http_authorization;
        proxy_pass http://127.0.0.1:8080/api/;
    }
    location ~ ^/auth/(resources/|realms/opennexus/(\.well-known/openid-configuration$|login-actions/|protocol/openid-connect/(auth|token|certs|logout|login-status-iframe\.html(/init)?|3p-cookies/step[12]\.html)$)) {
        set $auth_cookie $http_cookie;
        proxy_pass http://identity:8080;
    }
    location /auth { return 404; }
    location /health { return 404; }
    location /metrics { return 404; }
    location / { proxy_pass http://web:8080/; }
}
