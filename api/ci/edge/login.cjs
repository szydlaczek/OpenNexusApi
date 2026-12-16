// The Web #44 realm and Directory fixture, through real nginx instead of its Node proxy.
const { chromium } = require('playwright');
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const read = name => readFileSync(process.env.WEB_LAB + '/' + name, 'utf8');
const origin = 'https://127.0.0.1:18443';
const issuer = origin + '/auth/realms/web';
let phase = 'launch';
async function login() {
  const browser = await chromium.launch({ channel: 'chrome' });
  try {
    const page = await browser.newPage();
    let violations = 0;
    await page.route('**/*', async route => {
      const req = route.request();
      const url = new URL(req.url());
      if (url.origin !== origin || (await req.headerValue('authorization') && !url.pathname.startsWith('/api/'))) {
        violations++;
        return route.abort();
      }
      return route.continue();
    });
    phase = 'web';
    await page.goto(origin + '/customers');
    const button = name => page.getByRole('button', { name });
    await button('Zaloguj się').click();
    phase = 'PKCE';
    await page.waitForURL(issuer + '/protocol/openid-connect/auth**');
    const params = new URL(page.url()).searchParams;
    assert.equal(params.get('redirect_uri'), origin + '/callback');
    assert.equal(params.get('code_challenge_method'), 'S256');
    assert.equal(params.get('client_id'), 'web');
    await page.locator('#username').fill('dev');
    await page.locator('#password').fill(read('password').trim());
    phase = 'callback';
    const [api] = await Promise.all([
      page.waitForResponse(r => r.url().startsWith(origin + '/api/customers?')),
      page.locator('#kc-login').click(),
    ]);
    phase = 'tenant';
    assert.equal(api.status(), 200);
    const token = await api.request().headerValue('authorization');
    assert.ok(token.startsWith('Bearer '));
    const claims = JSON.parse(Buffer.from(token.split('.')[1], 'base64url'));
    const realm = JSON.parse(read('web-realm.json'));
    assert.equal(claims.iss, issuer);
    assert.ok([].concat(claims.aud).includes('opennexus-api'));
    assert.equal(claims.sub, realm.users.find(user => user.username === 'dev').id);
    assert.equal(claims.tenant_id, realm.clients[0].protocolMappers[1].config['claim.value']);
    assert.deepEqual((await api.json()).items, []);
    phase = 'logout';
    const [logout] = await Promise.all([
      page.waitForResponse(issuer + '/protocol/openid-connect/logout'),
      button('Wyloguj się').click(),
    ]);
    assert.equal(logout.request().method(), 'POST');
    await button('Zaloguj się').waitFor();
    assert.equal(page.url(), origin + '/customers');
    assert.equal(violations, 0);
    console.log('Chrome PKCE, issuer, audience, subject, tenant, Customers 200 and logout passed');
  } finally {
    await browser.close();
  }
}
login().catch(() => {
  console.error('Chrome check failed at ' + phase);
  process.exitCode = 1;
});
