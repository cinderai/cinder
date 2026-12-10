# CI

`.github/workflows/ci.yml` runs on PRs into and pushes to `dev`, `beta` and `main`:

- `build-and-test`: Release build of `Cinder.sln`, then `scripts/ci-test.sh`. That runs the whole
  suite once and re-runs every failed test alone, up to two more times. A few tests (tools face/mood,
  voice, schedule dash, RPC server, filter, three desktop paint tests) leak static state into each
  other and only pass alone. A test that also fails alone fails the job, and so does a run with more
  than 25 failures or a crashed test host.
- `format-and-scan`: the diff must not add tokens, private keys, LAN addresses outside the
  placeholder ranges or conflict markers. Shellcheck and the auto-update tests run here too.
- `large-files`: nothing over 10 MB.

`.github/workflows/release.yml` runs after CI passes on a push to `dev`, `beta` or `main` and
publishes `cinder-linux-x64.tar.gz` with its `.sha256`:

| branch | release | |
|---|---|---|
| `main` | `main-<short sha>` | marked latest, this is stable |
| `beta` | `beta-<short sha>` | prerelease |
| `dev` | `dev-<short sha>` | prerelease |

After a beta or dev release, older prereleases of that channel are deleted (with their tags) so
only the newest 3 stay. Main releases are never pruned. It can also be started by hand from the
Actions tab on any of the three branches.

The release workflow is started by `workflow_run`, and GitHub always takes that workflow file from
the default branch (`main`). Changes to `release.yml` only take effect for automatic releases once
they reach `main`.

CI checks out the cinder-ui branch with the same name (`dev`, `beta` or `main`) for the tests that
need it, and `main` for anything else.

## Tests that need cinder-ui

The dashboard, avatar, activity, scene, site, shell and Kestrel tests read files from a
`cinder-ui` checkout next to this repo (`../cinder-ui/ui`, `desktop_apps.json`, the avatar fixture).
cinder-ui is private, so CI needs a read-only deploy key to check it out:

1. `ssh-keygen -t ed25519 -N "" -C cinder-ci-read -f key` in an empty temp folder
2. cinder-ui -> Settings -> Deploy keys -> Add, paste `key.pub`, leave write access off
3. `gh secret set CINDER_UI_DEPLOY_KEY -R cinderai/cinder < key`
4. `gh secret set CINDER_UI_DEPLOY_KEY -R cinderai/cinder --app dependabot < key` (Dependabot PRs
   don't see normal Actions secrets)
5. delete both key files

Without the secret CI still runs, but skips the tests listed in `scripts/ci-needs-ui.txt` and says
so in a warning on the run.
