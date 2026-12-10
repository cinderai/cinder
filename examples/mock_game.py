#!/usr/bin/env python3
import asyncio
import random
import sys

from bridge_client import CinderClient

url = sys.argv[1] if len(sys.argv) > 1 else "ws://127.0.0.1:8000"
token = sys.argv[2] if len(sys.argv) > 2 else None
game = CinderClient(url, "Door Game", token)
state = {"room": 1, "safe": random.choice(["left", "right"])}


@game.action("pick_door", "Walk through the left or the right door.", {
    "type": "object",
    "properties": {"door": {"type": "string", "enum": ["left", "right"]}},
    "required": ["door"],
})
async def pick_door(args):
    door = args.get("door")
    if door not in ("left", "right"):
        return False, "door has to be left or right"
    if door == state["safe"]:
        state["room"] += 1
        state["safe"] = random.choice(["left", "right"])
        asyncio.create_task(next_room())
        return True, "safe! on to room %d" % state["room"]
    state["room"] = 1
    asyncio.create_task(next_room())
    return True, "a trap door, back to room 1"


async def next_room():
    await asyncio.sleep(1)
    await game.context("Room %d. Two doors, one of them is a trap." % state["room"], silent=True)
    await game.force("Pick a door.", ["pick_door"], state="## Room %d\n- left door\n- right door" % state["room"], ephemeral=True)


async def started(client):
    await client.context("You're playing Door Game: every room has two doors and one is a trap. Get as far as you can.")
    await next_room()


asyncio.run(game.run(started))
