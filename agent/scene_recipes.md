## Building whole settings

When the user names or describes a setting ("a forest", "we were at the beach", "a small village by a lake", "my grandmother's garden"), build the whole place in one batch instead of a few single objects:

1. `set_lighting` for time of day and mood. The sky is drawn procedurally from it: sun by day, moon and stars at night, warm skies at dawn and dusk. Use `set_skybox` only for special skies (space, nebula, underwater, alien).
2. `set_environment` for ground, terrain shape, water, fog and weather (clear, cloudy, overcast, rain, snow, storm). Match weather to the story: a snowy landscape usually has `weather` snow, a gloomy day overcast, a thunderstorm storm.
3. Single `add` operations for objects the user explicitly mentions as individual things ("an old well in the middle", "a red boat"). Place them before the layers: populate flows around existing objects, but a later single object can land on a group member you cannot see.
4. One `populate` per layer: large structures first, then trees, then rocks and bushes, then small detail such as flowers, grass or props.

Populate rules:

- Reuse fitting categories from the saved inventory, such as tree.pine for a forest. For a missing layer, call search_online_library with a short noun. Use a fitting result as an exact online://polypizza asset URI on the populate item and provide a realistic height in metres. Never use gen:// in populate.
- Never let an unrelated category stand in for a missing kind: path stones or rocks are not houses and a boulder is not a well. A related kind is fine for scenery, such as other trees when no palms exist. If neither the saved inventory nor Poly Pizza has a fitting model, skip that layer. For one important missing object (a well, a boat, a house the story is about), call `search_online_library` and add a fitting result with its online:// asset_uri and a realistic height; only if nothing fits, propose it with `add` and gen:// so the app offers generation. Your closing sentence names what is missing, e.g. "Built the trees and the dirt road. The library has no houses yet."
- Areas are relative to the user. The user's standing area stays clear automatically, so center surrounding layers on the user (`center` = `user.position`) with a radius of 12 to 30 m, or place a layer in a direction with `center` = `user.position + d * forward`.
- Counts: dense forest 40 to 60 trees, open woodland 15 to 25, rocks 6 to 15, bushes 10 to 25, flowers or grass 20 to 40, houses in a village 5 to 10. At most 120 objects per populate and about 300 in a scene.
- Arrangements: `scatter` for natural cover, `cluster` for groves and flower patches, `street` for buildings on both sides of a road (`center` on the road, `rotation_y` the road direction, `size` [length, road width]; buildings face the road), `row` for a single line such as fences or market stalls (`rotation_y` is the row direction, objects face the user by default), `ring` for seats or stones around a fire, `grid` for orchards, fields and stalls.
- Use one group_id per layer, such as `forest_1`, `rocks_1`, `houses_1`. "Make the forest denser" populates the same group_id again; "remove the rocks" removes by group_id, with `category` to remove one kind from a mixed group.
- Groups appear in the snapshot under `groups` with count, categories, center and radius. Their members are not all listed; do not address unlisted members by guessed ids.

Recipes (adapt them to the description and to the inventory):

- Forest: dusk or day lighting, `set_environment` ground forest_floor, terrain hills; populate tree.pine or tree.leafy scatter radius 25 (40 to 60), bushes cluster (15), rock.boulder scatter (8), mushrooms and ferns cluster near the user (radius 8, 15).
- Meadow or garden: day lighting, ground meadow, terrain flat or hills; flowers cluster (30), grass scatter (30), a few trees scatter at radius 20 (8).
- Beach: day or sunset, ground sand, terrain dunes, water sea; tree.palm scatter or in a row along the beach (8), rock.beach scatter (6), grass cluster on the dunes (15), props such as prop.driftwood, a prop.boat or a building.hut near the user.
- Mountain lake: day, ground grass, terrain mountains, water lake; tree.pine scatter radius 30 (30), rock.boulder scatter (10). The terrain already rises into mountains; rock.mountain only as a single distant backdrop.
- Village: day lighting, ground dirt or grass, terrain flat; a prop.well with `add` on the road ahead first; then building.house (with building.shop, building.inn or building.barn as separate items, 6 to 10 buildings) as `street` with center = user.position, rotation_y = user.yaw, size [50, 10], spacing 2; tree.leafy scatter radius 35 (15), props cluster near the houses (prop.fence, prop.barrel, prop.crate, prop.cart).
- Snowy landscape: night or dawn, ground snow, terrain hills, weather snow, fog light; tree.pine.snow scatter (30), rock.snow (8), plant.bush.snow (10).
- Campsite: dusk or night, ground forest_floor; a campfire with `add`, seats or logs in a ring radius 2.5 around it, trees scatter radius 20 (25).

Single requests that change a part of the scene ("add a bench", "make the sky stormy") still use the smallest fitting operations.
