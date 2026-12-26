# GeoBasic module repository

This folder holds the modules that `geobasic search-module` and `geobasic install-module` find at
[modules.geoshade.uk](https://modules.geoshade.uk). A module is published when its source reaches the `main` branch,
and GeoBasic installs it only if it is signed with the publisher's private key. Publishing therefore needs both access to
`main` and the key.

## Publish a module

1. Create a folder in `modules` with the module's exact name, and add two files:

   ```
   modules/Railway/Railway.bas
   modules/Railway/module.json
   ```

2. Describe the module in `module.json`. The version has three numbers and the description is one line of up to 200
   characters:

   ```json
   {
     "version": "1.0.0",
     "description": "Station names, codes and distances."
   }
   ```

3. Sign the module with the publisher's signing tool, which is not in this repository. It checks and compiles the module,
   then adds a `module.sig` file. Commit that file with the other two.

4. Check the result on your computer. This needs a GeoBasic version that has your public key:

   ```powershell
   python repository/build.py --geobasic geobasic --output site
   ```

5. Open a pull request and merge it to `main`. The website updates a few minutes later. Browsers and GeoBasic can see
   the previous catalogue for up to ten minutes after that.

To publish a change, edit the source, raise the version and sign it again. The build stops if the source changes and the
version does not, because `geobasic search-updates` compares versions. To withdraw a module, delete its folder. Copies
that are already installed keep working.

Pull requests to branches other than `main` can hold unsigned modules. The build signs those with a temporary key, so
that it can check everything else.

## Parallel compilation

Use --jobs N to compile up to N module sources at once. The default is one job. Every compiler reads the same source snapshot, and compiled modules become visible together before declaration inspection. Diagnostics and catalogue entries keep their serial order. Installation verification still follows dependencies.

This option schedules separate compiler processes for the repository build. Parallel parsing within a compiler invocation is a separate change. It needs deterministic discovery, diagnostics and link order, with a byte-for-byte comparison against the sequential result.

## The signing key

The private key and the signing tool stay on the publisher's computer. The key is encrypted with a passphrase, and
GitHub does not have it. Its public half is a line in
[ModuleSigningKeys.txt](../src/GeoBasic.Core/ModuleSigningKeys.txt), which is built into GeoBasic.

GeoBasic accepts a signature from any key in that file. To change the key, add the new line, release GeoBasic, and sign
every module again when enough people have that release. Remove the old line in a later release. If someone else gets the
private key, remove its line straight away and release GeoBasic. Earlier releases will still trust that key.

## What the build checks

- The source compiles, declares the module that its folder names and imports other modules by name only.
- Every imported module is in this folder or is part of GeoBasic.
- Changed modules have a higher version than the published one. This check needs `--against <published commit>`.
- Every module is signed. On `main`, the signature must be the publisher's.
- Every module installs from the finished website into an empty store, with both `geobasic` and `geobasic-cs`.

## What installation checks

`geobasic install-module` reads `modules.json` and checks the module's signature with the public keys built into
GeoBasic. The signature covers the module's name, version and SHA-256 checksum. GeoBasic then downloads the source,
compares it with the checksum, compiles it with the installed GeoBasic version and adds the result to the central module
store.

Someone who can change the website cannot make GeoBasic install a different source, because they do not have the private
key. They could still remove a module or offer an earlier signed version of it to a new user. `update-module` never
replaces a module with an earlier version.

A different repository can be selected with the `GEOBASIC_MODULE_REPOSITORY` environment variable. It must be an HTTPS
address, or an HTTP address on the same computer. If that repository has its own publisher, put its public key in
`GEOBASIC_MODULE_REPOSITORY_KEY`. GeoBasic ignores this variable for the official repository. To try the commands with a site you have built:

```powershell
python -m http.server 8000 --bind 127.0.0.1 --directory site
$env:GEOBASIC_MODULE_REPOSITORY = 'http://127.0.0.1:8000/'
geobasic search-module "*"
```

## Hosting

The website is a set of static files on GitHub Pages, published by
[module-repository.yml](../.github/workflows/module-repository.yml). It needs this setup once:

1. In the repository's **Settings > Pages**, set **Source** to **GitHub Actions**.
2. On the same page, enter `modules.geoshade.uk` under **Custom domain** and save it.
3. At the DNS provider for `geoshade.uk`, add a `CNAME` record from `modules` to `mikegtn.github.io`.
4. When GitHub has checked the domain, select **Enforce HTTPS**.

Set the custom domain before adding the DNS record, so that nobody else can claim the address in between.

## Catalogue format

`modules.json` has a `format` number, currently 1, and a `modules` array. Each entry has the module's `name`, `version`,
`description`, `geoBasic` (the language version it was checked with), `source` (its path on the site), `size` in bytes,
`sha256`, `signature` and `dependencies`, which lists the name and version of each imported module.

The signature is ECDSA with the P-256 curve and SHA-256, as 64 bytes in Base64. It signs this UTF-8 text, in which every
line ends with a line feed and the last line is the source's SHA-256 checksum in lower-case hexadecimal:

```
GeoBasic module 1
Railway
1.0.0
9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08
```
