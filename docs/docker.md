# Running Sovrant Web in Docker

One container runs Sovrant Web with the whole runtime and a SQLite database. There is no image for Sovrant Server yet.

You need Docker Engine with Compose 2.24 or later (Linux), or Docker Desktop using Linux containers (Windows, macOS).

## Start

From the repository root:

```bash
docker compose up -d --build
```

Open <http://localhost:5100> and create your account. **The first account becomes the admin.** Then pick a model in the chat box's model menu.

## Settings (optional)

It starts without any settings; you can add a provider in the app. To set keys and defaults up front, copy the example file and uncomment what you need:

```bash
cp .env.example .env        # PowerShell: Copy-Item .env.example .env
docker compose up -d
```

`.env` is read when the container is created and is never copied into the image. Put comments on their own lines when using `docker run --env-file`, which keeps anything after a value as part of it.

Compose fixes a few settings so your data stays on the volume: the database, key, artifact, chat file and log paths, the runtime mode and the port inside the container. `SOVRANT_WEB_PORT` in `.env` changes the port on your computer.

## Your data

The `sovrant-data` volume, mounted at `/data`, holds the SQLite database, **the encryption key** (`/data/.sovrant/credentials/.keystore`), artifacts, chat files, voice models, logs and settings. Without the key, saved provider keys cannot be read, so back up the whole volume.

It survives `docker compose down`, rebuilds and upgrades. **`docker compose down -v` deletes it.**

Back up (stop first, so the database is not being written):

```bash
docker compose stop
docker run --rm -v sovrant-data:/data -v "${PWD}:/backup" alpine tar czf /backup/sovrant-data.tgz -C /data .
docker compose start
```

Restore into an empty volume:

```bash
docker compose down
docker volume rm sovrant-data
docker compose create
docker run --rm -v sovrant-data:/data -v "${PWD}:/backup" alpine tar xzf /backup/sovrant-data.tgz -C /data
docker compose start
```

The backup contains your key, so keep it somewhere private.

## Upgrade

```bash
git pull
docker compose up -d --build
```

The database upgrades itself on start. Back up first.

## Other machines

Only the computer running Docker can connect by default. On a cloud server managed by Coolify, follow [Coolify](#coolify-or-another-hosted-proxy) instead of the steps here. Otherwise, create the admin account first, put Sovrant behind HTTPS (a reverse proxy), then set these in `.env`:

```bash
SOVRANT_DOCKER_BIND=0.0.0.0
SOVRANT_TRUSTED_PROXIES=<your proxy's address or network>
```

See [Running Web for a team](../README.md#running-web-for-a-team) and [TLS](ssl.md).

## Coolify (or another hosted proxy)

Not yet tried on a real Coolify server; this follows [Coolify's Compose documentation](https://coolify.io/docs/applications/builds/docker-compose). No `.env` file is needed: add variables on the resource's Environment Variables page.

1. Create a resource from this Git repository using the **Docker Compose** build pack, with `compose.yaml` as the file. Leave the domain empty and deploy.
2. Create the admin account before the app is public. From your computer, open a tunnel to the server and browse to <http://localhost:5100>:

   ```bash
   ssh -L 5100:127.0.0.1:5100 user@your-server
   ```

3. Set `SOVRANT_TRUSTED_PROXIES` to the address range of the network Coolify's proxy uses to reach the container (find it with `docker network inspect`).
4. On the Domains page, give the `web` service your address with the container's port, for example `https://sovrant.example.com:5100`, and redeploy. Visitors use `https://sovrant.example.com`; the proxy handles HTTPS. Do not change `SOVRANT_DOCKER_BIND`.

Coolify may name the volume differently. Check with `docker volume ls` before using the backup commands above.

## Without Compose

```bash
docker build -t sovrant-web .
docker run -d --name sovrant-web --restart unless-stopped \
  -p 127.0.0.1:5100:5100 -v sovrant-data:/data sovrant-web
```

Add `--env-file .env` if you have one.

## Folders on your computer

The container sees only its own files. File and shell tools are off on Web unless an admin turns them on under Governance. If they need to work on a folder of yours, mount it in `compose.yaml` (for example `- ./work:/work`) and add it in Governance. On Linux the folder must be writable by user 1654, which the container runs as.
