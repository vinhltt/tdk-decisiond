# License texts

`eng/ci/third-party-licenses.sh` puts these texts into the `THIRD-PARTY-LICENSES.txt` file of a release. They are here because
the packages they belong to do not contain them:

- `openssl.txt`: `LICENSE.txt` of OpenSSL 3.5.10.
- `musl.txt`: `COPYRIGHT` of musl 1.2.6.
- `<package id in lower case>.txt`: a NuGet package without a license file.
- `eff-large-wordlist.txt`: attribution for the word list in `src/Tdkd.Vault/Passphrases`. The script compares the list with
  the checksum in this text, because the text says that the list is unchanged.

All other texts come from the NuGet packages of the build.
