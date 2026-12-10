import asyncio
import json
import os
import sys

repo = os.environ.get("CINDER_PY", os.path.join(os.path.dirname(__file__), "..", "..", "..", "cinder-ui"))
sys.path.insert(0, os.path.abspath(repo))

import discord
from discord import app_commands

import bot

out = sys.argv[1]


class Side:
    pass


async def main():
    client = discord.Client(intents=discord.Intents.none())
    side = Side()
    side.tree = app_commands.CommandTree(client)
    bot.CinderClient.register_commands(side)
    guild = discord.Object(id=1)
    side.tree.copy_global_to(guild=guild)
    seen = {}

    async def upsert(application_id, guild_id, payload):
        seen["payload"] = payload
        return []

    client.http.bulk_upsert_guild_commands = upsert
    client._connection.application_id = 5
    await side.tree.sync(guild=guild)
    intents = discord.Intents.default()
    intents.message_content = True
    intents.members = True
    intents.voice_states = True
    vectors = {"tree": seen["payload"], "intents": intents.value, "chunks": chunk_cases(), "clean": clean_cases()}
    with open(out, "w", encoding="utf-8") as f:
        json.dump(vectors, f, ensure_ascii=False, indent=1, sort_keys=True)
        f.write("\n")


def chunk_cases():
    words = ["hey", "cinder", "\U0001F600\U0001F600", "ok\nthen", "x" * 300, "line\n", "  ", "\u00e9t\u00e9"]
    cases = []
    import random
    rng = random.Random(6)
    for size in (10, 25, 2000):
        for n in (0, 1, 5, 40, 400, 1200):
            text = "".join(rng.choice(words) + rng.choice([" ", "", "\n", "  "]) for _ in range(n))
            cases.append({"text": text, "size": size, "out": list(bot.chunks(text, size))})
    cases.append({"text": "a" * 4500, "size": 2000, "out": list(bot.chunks("a" * 4500))})
    cases.append({"text": ("word " * 900), "size": 2000, "out": list(bot.chunks("word " * 900))})
    return cases


class Who:
    def __init__(self, id, display_name):
        self.id = id
        self.display_name = display_name
        self.name = display_name


class Place:
    def __init__(self, members, roles, channels):
        self.members = members
        self.roles = roles
        self.channels = channels

    def get_member(self, id):
        return self.members.get(id)

    def get_role(self, id):
        return self.roles.get(id)

    def _resolve_channel(self, id):
        return self.channels.get(id)


class Msg:
    def __init__(self, content, guild, mentions, role_mentions):
        self.content = content
        self.guild = guild
        self.mentions = mentions
        self.role_mentions = role_mentions


def clean_cases():
    members = {111111111111111111: Who(111111111111111111, "mia"), 222222222222222222: Who(222222222222222222, "joe")}
    roles = {333333333333333333: Who(333333333333333333, "crew")}
    channels = {444444444444444444: Who(444444444444444444, "general")}
    texts = [
        "hey <@111111111111111111> and <@!222222222222222222>",
        "<@&333333333333333333> <#444444444444444444> <#555555555555555555>",
        "@everyone @here <@999999999999999999> <@&999999999999999999>",
        "@111111111111111111 @!111111111111111111 @&12345678901234567 <@12345>",
        "plain text \U0001F600 no mentions",
    ]
    out = []
    for guild in (True, False):
        place = Place(members, roles, channels) if guild else None
        mentions = [Who(999999999999999999, "ghost")]
        for t in texts:
            got = discord.Message.clean_content.function(Msg(t, place, mentions, []))
            out.append({"text": t, "guild": guild, "out": got})
    return out


asyncio.run(main())
