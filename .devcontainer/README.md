# Dev Containers for .NET, [Keycloak](https://www.keycloak.org) and [Apereo CAS](https://apereo.github.io/cas/)

## Requirements

- [Podman](https://podman.io/) (recommended) or [Docker Engine](https://docs.docker.com/install/)
- [Podman Compose](https://github.com/containers/podman-compose) or [Docker Compose](https://docs.docker.com/compose/)
- [mkcert](https://github.com/FiloSottile/mkcert)
- DevContainer-compatible IDE (e.g. Visual Studio Code, JetBrains IDEs, Zed) or Dev Container CLI
- Bash

## Getting Start

`../scripts/setup.sh` walks through the steps below and checks each one;
`../scripts/setup.sh --check` only checks.

```sh
# set up TLS certs in Host. Names under .localhost resolve to loopback, so
# this does not edit /etc/hosts and does not need sudo.
mkdir -p .secrets
mkcert -cert-file .secrets/cert.pem -key-file .secrets/key.pem auth.dev.localhost cas.dev.localhost app.dev.localhost

# starting container
podman compose up -d

# optional: native Apereo CAS as well
podman compose --profile apereo up -d cas

# run the AspNetCoreSample
dotnet run --project ../samples/AspNetCoreSample/AspNetCoreSample.csproj
```

Names under `.localhost` resolve to loopback on macOS, Windows, and current Linux ([RFC 6761](https://datatracker.ietf.org/doc/html/rfc6761#section-6.3)). Delete existing files in `.secrets` before regenerating a certificate that was issued for `auth.dev.local`, or without all three names: Apereo CAS serves `cas.dev.localhost`, and calls back the sample apps on `app.dev.localhost`.

Trust the mkcert CA once per machine. Certificate generation does not run `mkcert -install`.

### Machines where `mkcert -install` can write the system trust store

```sh
mkcert -install
```

### macOS without `sudo`

`mkcert -install` tries to write `/Library/Keychains/System.keychain` and fails without `sudo`. Import the CA into the personal login keychain instead. macOS asks for the login password or Touch ID. Chrome and Safari honor that user trust setting.

```sh
# Omit -d so the cert is trusted in the user domain, not the admin domain.
# https://github.com/FiloSottile/mkcert#supported-root-stores
security add-trusted-cert -r trustRoot -k ~/Library/Keychains/login.keychain-db "$(mkcert -CAROOT)/rootCA.pem"
```

Quit Chrome or Safari with `Cmd + Q` if either was already open, then start it again.

### One request, without changing the keychain

```sh
curl --cacert "$(mkcert -CAROOT)/rootCA.pem" 'https://auth.dev.localhost:8443/realms/demo'
```

curl 7.85 and later resolves any name ending in `.localhost` to loopback and ignores DNS, including the Keycloak alias in `compose.yaml`. On the host that is the published port `127.0.0.1:8443`. Inside the `dotnet` service, curl hits that container's own loopback; .NET uses the alias.

> [!TIP]
> You can override local toolchain environment variables in `mise.local.toml` (git-ignored) to customize the compose engine:
>
> ```toml
> [env]
> CONTAINER_COMPOSE = "podman compose"
> ```

## URLs

- [Keycloak Master Admin Console](https://auth.dev.localhost:8443/admin/master/console)
- [Keycloak Demo Account Console](https://auth.dev.localhost:8443/realms/demo/account)
- [Apereo CAS login](https://cas.dev.localhost:8444/cas/login) (profile `apereo`)

## Credentials

### Keycloak admin in Master realm

- Username: `admin`
- Password: `admin`

### Keycloak user in Demo realm

- Username: `test`
- Password: `test`

### Apereo CAS user

- Username: `test`
- Password: `test`

Configured in `cas/config/cas.properties`; `cas/services/` admits the sample apps on `https://localhost:*`.
