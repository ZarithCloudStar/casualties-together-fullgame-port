# Skin catalog and website handoff

The skin menu opens the catalog under its existing modal. Use **Local library** to browse editor JSON files placed under `BepInEx/plugins/CustomSprites/Catalog/expie`, `milky` or `dune`. The official catalog also falls back to this library if its first page is unavailable. The existing folder import handles PNG-based skins.

The official adapter uses HTTPS requests to `casutogether.com` for the 5.5.7 catalog pages, preview PNGs and editor JSON. A downloaded skin is eligible for installation when its SHA-256 matches official metadata or a SHA-256 digest response header. Catalog previews are static. Verified JSON is cached by digest and checked again on reads. Catalog installs are capped at 8 MiB of editor JSON. Art that exceeds the existing multiplayer package limits can be installed for local use.

Slot selection and confirmation take place in the game. Installation stages the editor JSON and moves the previous slot into the species backup directory. If the filesystem interrupts the replacement, recovery handles pending slot directories before normal slot setup. The game's current skin lock and cooldown apply.

## Website one-click installation

The editor posts `species`, `name` and `skin` to the loopback endpoints `GET /v1/ping` and `POST /v1/import-skin` at `http://127.0.0.1:27123/`. This build enables the bridge with the same browser checks as upstream: loopback peer, exact `Origin: https://casutogether.com`, editor Referer or `X-Together-Skin-Editor: 1`, CORS only for that origin, bounded body and JSON structure, and the existing skin lock/cooldown checks.

Imports are queue-capped and drained on the Unity main thread. The skin menu opens with the editor skin name and shows **Install** on the slot cards; the user must choose a slot before the existing catalog installer stages, backs up and activates it. The app never writes an arbitrary path from the request.

No publisher signature or trusted digest is provided by the upstream editor handoff. This build therefore accepts the same browser-origin trust model as upstream, not cryptographic publisher authenticity; local processes that can spoof the origin are outside that boundary. The local library and exported JSON path remain available when the website is unavailable.

