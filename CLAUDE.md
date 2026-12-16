# Working in this project

## Delete test worlds when testing concludes

A generated mod is roughly 0.5 to 1 GB, and a round of testing makes several. Once the testing they were made for is finished, delete them before ending the task:

- test mods written with `--mod`, and their `.mod` files
- debug image folders written with `--out`
- scratch builds of the generator, and cached heightmaps

Keep the settings files, logs and any comparison pictures: they are small, and enough to make the world again.

Only delete what this session made. Never delete a world in the game's own mod folder (`Documents\Paradox Interactive\Crusader Kings III\mod`), a verification baseline, or another session's files without asking first.
