# Profiles

A profile is a named set of keys with its own budget and model lists. Use one for each purpose that should have its own key or its own limit, for example `sample-dev` and `sample-prod`.

```sh
tdkd-broker profile add sample-prod
tdkd-broker key add --profile sample-prod --provider openai
tdkd-broker profile list
tdkd-broker profile rm sample-prod
```

The same provider can have another key in each profile. Removing a profile removes its keys from the vault, but the keys stay valid until you revoke them at the provider.

## Choose the profile for a project

Bind a folder to a profile. Everything below that folder uses it:

```sh
tdkd-broker profile bind ~/work/sample sample-dev
```

This is stored in your own `config.json`, not in the project. For a whole team, commit a file `.agents/.tdkd.json` to the repository instead. It holds only the name, and each member needs a profile of that name in their own vault:

```json
{ "profile": "sample-dev" }
```

## Which profile is used

The first of these that names a profile wins:

1. the option `--profile`;
2. the variable `TDKD_PROFILE`;
3. the folder you bound with `profile bind`; if several contain the current folder, the innermost one;
4. `.agents/.tdkd.json` in the current folder or, inside a Git repository, in a folder above it up to the top of the repository. On Linux and macOS, the file and its folder `.agents` count only when they belong to you or to root, so nobody else can choose a profile for you in a shared folder such as `/tmp`;
5. the default profile.

`tdkd status` shows the selected profile and which of these chose it. If that profile is not unlocked, `tdkd` stops with exit code 21. It never uses another profile instead, so a question cannot end up with the wrong account.

## Change a default

The first profile you add becomes the default profile, and the first provider of a profile becomes its default provider.

```sh
tdkd-broker profile set-default sample-dev
tdkd-broker profile set-provider sample-dev openrouter
```

The default profile applies at once. The default provider is part of the vault and applies after the next `tdkd-broker unlock`.

## Undo a binding

There is no command for this. Open `config.json` (on Linux `~/.config/tdkd/config.json`) in an editor and delete the entry of the folder from `projects`:

```json
{
  "schema_version": 1,
  "default_profile": "sample-dev",
  "projects": [
    { "path": "/home/sample/work/sample", "profile": "sample-dev" }
  ]
}
```

To use another profile for the folder, run `tdkd-broker profile bind` again with the new name. It replaces the entry.

## A profile is not a boundary

The rules above are there for convenience. An agent in one project can name any other profile that is unlocked, and it can edit `config.json` and `.agents/.tdkd.json`. A profile that is not unlocked cannot be used by anybody. So unlock only the profiles you need now:

```sh
tdkd-broker unlock --profile sample-dev
```
