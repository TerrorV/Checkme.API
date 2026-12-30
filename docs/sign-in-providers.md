# Sign-in providers

How to let people sign in with Google, Facebook, Okta or any other OpenID Connect provider (CM-095). Contract: [accounts-v1.md](accounts-v1.md). Settings: README "Gateway: accounts". The providers' pages were read on 2026-12-26; menus change, the values to enter rarely do.

Registering the app and entering a real secret is an owner action (CM-106). It needs the public https address (CM-053): Google and Facebook do not send people back to a plain http address other than `localhost`.

## The same for every provider

1. Choose a name, for example `google`: a-z, 0-9 and `-`. `facebook` is kept for Facebook, `test` is taken.
2. Register this address at the provider, exactly, without a slash at the end:

   ```
   <Accounts:PublicOrigin>/accounts/v1/signin/<name>/callback
   https://app.example/accounts/v1/signin/google/callback
   ```

3. Give the gateway what the provider shows you, as environment variables. **Never put the secret into the repo, a chat, a ticket or a command line.**

   ```
   Accounts__Enabled=true
   Accounts__PublicOrigin=https://app.example
   Accounts__Providers__google__Authority=https://accounts.google.com
   Accounts__Providers__google__ClientId=...
   Accounts__Providers__google__ClientSecret=...
   ```

4. Test sign-in must be off (`Accounts:TestSignIn`); the gateway refuses to start with both. Restart it. The provider is now in `GET /accounts/v1/providers`.

5. The https address usually ends at a reverse proxy in front of the gateway. Then set `Gateway__TrustedProxies` to the proxy's address (README "Gateway: accounts"); without it all people count as one address, and the limits on sign-ins soon turn everyone away. `Accounts:AllowInsecureHttp` must be off too.

What we ask for: the scopes `openid profile`, at Facebook `public_profile`. Never the e-mail address, so do not add it at the provider. What we keep: the subject (a meaningless ID) and a first display name. Tokens of the provider are used once and forgotten.

An account belongs to the provider's issuer and subject. So:

- The name in the configuration can be changed later (and the callback address with it); the accounts stay.
- When the **issuer** changes, everyone gets a new, empty account. At Okta that happens when switching between its two authorization servers or to a domain of your own: decide before the first person signs in.

## Google

In the [Google Cloud console](https://console.cloud.google.com/), in a project of its own, under **Google Auth Platform**:

| Page | Enter |
| --- | --- |
| Branding | App name, support e-mail, home page, privacy policy, developer contact. The app's domain under "Authorized domains". |
| Audience | User type **External**. While the status is "Testing", publish the app with "Publish app" before inviting people. |
| Clients | "Create client", type **Web application**. The callback address under "Authorized redirect URIs"; "Authorized JavaScript origins" stays empty. |

- `Authority`: `https://accounts.google.com`
- `ClientId` and `ClientSecret`: shown when the client is created. **The secret is shown only then**; if it is lost, add a second one and remove the first.
- The address must be https with a real domain name, not an IP address. A change can take minutes to hours to work; until then Google shows `redirect_uri_mismatch`.
- App name and logo are shown to everybody only after Google has verified the brand.

## Facebook

Facebook has no OpenID Connect for this, so Microsoft's own package is used. At [developers.facebook.com](https://developers.facebook.com/apps/creation/) create an app with the use case "Authenticate and request data from users with Facebook Login", then:

| Page | Enter |
| --- | --- |
| Facebook Login, Settings | The callback address (name `facebook`) under **Valid OAuth Redirect URIs**. Leave "Strict Mode" and "Enforce HTTPS" on. |
| App settings, Basic | App domain, contact e-mail, icon, category, terms of service, privacy policy, and how people have their data deleted (in the app: account menu, delete account). |

```
Accounts__Providers__facebook__ClientId=<App ID>
Accounts__Providers__facebook__ClientSecret=<App Secret>
```

- There is no `Authority`; the gateway refuses to start with one.
- App ID and App Secret are in the basic settings.
- In development mode only people with a role in the app can sign in. Switch it to **Live** for everybody else.
- `public_profile` is granted to every app; nothing else is asked for.
- The ID Facebook gives us is made for this one app. With a new app at Facebook everyone gets a new, empty account.
- The package (10.0.x) calls version 22.0 of Facebook's API, which Facebook keeps until 2027-05-20. After that Facebook answers such calls with its oldest version still in use. Update the package before then and try a sign-in.

## Okta

In the Admin Console, **Applications**, "Create App Integration": sign-in method **OIDC - OpenID Connect**, application type **Web Application**.

| Field | Enter |
| --- | --- |
| Grant type | **Authorization Code** only |
| Sign-in redirect URIs | The callback address |
| Sign-out redirect URIs | Empty; signing out here ends our session, not the one at Okta |
| Assignments | Who may sign in. Okta refuses people who are not assigned. |
| Client authentication | **Client secret**. "Proof Key for Code Exchange (PKCE)" can be required; we always send it. |

- `Authority`: `https://<your Okta domain>`, Okta's own authorization server, which is enough for signing in. `https://<your Okta domain>/oauth2/default` works too when that server has an access policy. They are two issuers, see above.
- `ClientId` and `ClientSecret`: on the application's "General" tab.

## Any other OpenID Connect provider

It needs a discovery document at `<Authority>/.well-known/openid-configuration` with one fixed issuer (at Microsoft Entra ID: the address of one tenant, not `common`), the authorization code flow, and a client with a secret. The way described above for Okta applies.

## When a sign-in fails

The person comes back to the app with `signin=cancelled` or `signin=failed` in the address. The gateway logs one entry, category `Checkme.Gateway.Accounts`: `Sign-in with google failed: <reason>`. The provider's own text is left out on purpose, because it can hold names and tokens.

| Reason | Usual cause |
| --- | --- |
| `invalid_client` | Wrong client ID or secret |
| `invalid_grant` | The code was used before or is too old; try again |
| `IDX20803`, `IDX20804` | The provider's discovery document cannot be read: wrong `Authority`, or no way out to the internet |
| `IDX10...` | The ID token was refused. `IDX10214`: for another client; `IDX10205`: from another issuer; `IDX10222`, `IDX10223`: check the clock of this machine |
| `IDX21323` | The nonce is not one of this browser |
| `AuthenticationFailureException` | The answer did not belong to a sign-in begun in this browser: opened twice, after more than 15 minutes, in another browser, or with cookies blocked. With Facebook also a wrong App Secret. |
| `HttpRequestException`, `TaskCanceledException` | The provider did not answer, or answered with an error |

An error on the provider's own page (such as `redirect_uri_mismatch`) never reaches the gateway: compare the callback address there with step 2.
