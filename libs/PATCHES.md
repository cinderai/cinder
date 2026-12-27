# Where these DLLs come from

They're [Discord.Net](https://github.com/discord-net/Discord.Net) 3.20.1 (MIT), built from source at commit `4e2e8782d39eb8504d0a2e10aac458bfb8df2c25` with the .NET 8 target. The license text is in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

That commit is [pull request 3288](https://github.com/discord-net/Discord.Net/pull/3288) by Lennart Stöhr. Without it the bot rejects its own join in DAVE, Discord's voice encryption, and every voice packet comes in as garbage ([issue 3281](https://github.com/discord-net/Discord.Net/issues/3281)). The fix changes two files:

- `src/Discord.Net.WebSocket/Audio/DaveSessionManager.cs`: the bot's own id counts as a known user
- `tools/Discord.Net.Dave/Utils.cs`: the user ids passed to libdave end with a null byte

I didn't change anything else. The [diff is on GitHub](https://github.com/discord-net/Discord.Net/commit/4e2e8782d39eb8504d0a2e10aac458bfb8df2c25). It was merged upstream on 2026-11-11, so once a release has it these can be swapped for the normal NuGet package.

`Discord.Net.Dave.dll` is part of Discord.Net too, it's the wrapper around libdave from `tools/Discord.Net.Dave`. libdave itself isn't in here.

## Build them yourself

```
scripts/build-discord-net.sh /tmp/discord-net
```

Leave the folder out and it writes over the ones in `libs/`. It needs the .NET SDK and git.

I rebuilt them on 2026-12-27 to check. All seven come out the same size. They aren't the same byte for byte: six differ in about 70 bytes each, which are the build ids, and `Discord.Net.Dave.dll` differs in more because a newer SDK generated its native calls (8.0.15 instead of 8.0.14).
