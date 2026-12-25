# GeoBasic module repository

This folder holds the modules that `geobasic search-module` and `geobasic install-module` find at
[modules.geoshade.uk](https://modules.geoshade.uk). A module is published when its source reaches the `main` branch,
so only people who can merge to `main` can publish.

## Publish a module

1. Create a folder in `modules` with the module's exact name, holding two files:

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

3. Check the result on your computer:

   ```powershell
   python repository/build.py --geobasic geobasic --output site
   ```

4. Open a pull request and merge it to `main`. The website updates a few minutes later. Browsers and GeoBasic can see
   the previous catalogue for up to ten minutes after that.

To publish a change, edit the source and raise the version. The build stops if the source changes and the version does
not, because `geobasic search-updates` compares versions. To withdraw a module, delete its folder. Copies that are
already installed keep working.

## What the build checks

- The source compiles, declares the module that its folder names and imports other modules by name only.
- Every imported module is in this folder or is part of GeoBasic.
- Changed modules have a higher version than the published one. This check needs `--against <published commit>`.
- Every module installs from the finished website into an empty store, with both `geobasic` and `geobasic-cs`.

## What installation checks

`geobasic install-module` reads `modules.json`, then downloads the module's source. It compares the source with the
SHA-256 checksum in the catalogue, compiles it with the installed GeoBasic version and adds the result to the central
module store. The checksum detects a damaged or incomplete download. It does not protect against someone who can change
the website itself, because the catalogue and the source come from the same place.

A different repository can be selected with the `GEOBASIC_MODULE_REPOSITORY` environment variable. It must be an HTTPS
address, or an HTTP address on the same computer. To try the commands with a site you have built:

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
`sha256` and `dependencies`, which lists the name and version of each imported module.
