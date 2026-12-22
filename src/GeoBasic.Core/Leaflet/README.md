# Leaflet distribution

GeoBasic bundles the official Leaflet 1.9.4 distribution from the npm package `leaflet@1.9.4`, under its BSD-2-Clause [licence](LICENSE). The version, licence and integrity can be verified at [npm](https://www.npmjs.com/package/leaflet/v/1.9.4).

`leaflet.js`, `leaflet.css`, `images/` and `LICENSE` are copied from the official package. The package's npm integrity value is `sha512-nxS1ynzJOmOlHp+iL3FyWqK89GtNL8U8rvlMOsQdTTssxZwCXh8N2NB3GDQOL+YR3XnWyZAxwQixURb+FA74PA==`.

`map.html` and `map.js` implement GeoBasic's portable map viewer. The exporter embeds the Leaflet CSS, JavaScript, CSS image resources and licence alongside the map's geographic data, so the HTML can render vectors offline. External basemap requests use the browser only when a supported tile source is configured. The public OpenStreetMap service requires HTTP(S) page hosting and [compliance with its tile usage policy](https://operations.osmfoundation.org/policies/tiles/).
