# Custom endpoints

Use an endpoint when you want to ask a gateway or a model server of your own instead of a built-in provider.

## Add an endpoint

```sh
tdkd-broker endpoint add sample-gw --profile sample-dev --origin https://gateway.sample.example --format systemone --auth-header Authorization
tdkd-broker unlock
tdkd is --question 'Is 17 a prime number?' --provider sample-gw --model sample-model-1
```

You are asked for the key at a prompt that does not show it. Press Enter if the endpoint needs none.

- **`--origin`** is the scheme, the host and the port, without a path. The key is tied to it and is sent nowhere else. To change the address, remove the endpoint and add it again.
- **`--format`** is the interface the server speaks. It also decides which paths are open:

  | Format | Paths | Model when you name none |
  |---|---|---|
  | `systemone` | `POST /v1/systemone`, `GET /v1/models` | `jev-1.16.0` |
  | `openai-decisions` | `POST /v1/decisions` | `gpt-6-luna` |
  | `gemini-decisions` | `POST /v1beta/decisions` | `gemini-decision-2` |

- **`--auth-header`** is the header that carries the key. `Authorization` sends `Bearer` and the key. Any other header, such as `x-api-key`, sends the key alone.

Your server probably has another model than the one in the table. Allow exactly that one, and it becomes the default, so that nobody has to write `--model`:

```sh
tdkd-broker model allow sample-model-1 --profile sample-dev --provider sample-gw
tdkd-broker unlock
```

## See and remove endpoints

```sh
tdkd-broker endpoint list
tdkd-broker endpoint rm sample-gw --profile sample-dev
```

## Plain http works only on this machine

An origin with `http` is accepted only for `127.0.0.1`, `::1` and `localhost`, because the key would otherwise cross the network in plain text. Use `https` for everything else.

## Use a private certificate authority

If the certificate of your server comes from an authority of your own, pass its certificate as a PEM file:

```sh
tdkd-broker endpoint add sample-gw --profile sample-dev --origin https://gateway.sample.example --format systemone --auth-header x-api-key --ca-file sample-ca.pem
```

The content is copied into the vault, so you can delete the file. The endpoint is then trusted only through this authority, not through those of the system. When the authority changes, remove the endpoint and add it again.

## The host name is not found

The Linux programs are static and look names up only in `/etc/hosts` and through the servers in `/etc/resolv.conf`. Names from mDNS, such as `printer.local`, and names from other sources in `/etc/nsswitch.conf` are not found. Add the name to `/etc/hosts`, or use one that your DNS server knows.

## A model on this machine, without a key

A model server on your own machine needs no key and therefore no broker. Write it into `~/.config/tdkd/config.json` yourself ([other systems](setup-and-unlock.md#where-the-files-are) use other folders):

```json
{
  "schema_version": 1,
  "local_endpoints": [
    {
      "name": "sample-local",
      "origin": "http://127.0.0.1:8080",
      "format": "systemone",
      "model": "sample-model-1"
    }
  ]
}
```

If the file exists already, add only the part `local_endpoints`. Then name the endpoint in the question:

```sh
tdkd is --question 'Is 17 a prime number?' --provider sample-local
```

Know these rules:

- The address must be on this machine. `tdkd` calls it directly, without budget, model list or audit log.
- It is used only when `--provider` names it.
- **It is looked up before an endpoint of the same name in the vault.** An agent can edit this file, so it can point a name at a program of its own, which then sees the question and invents the answer. It never receives a key this way. A built-in provider cannot be replaced like this.
