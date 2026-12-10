#!/usr/bin/env python3
import asyncio
import json
import sys

import websockets


class CinderClient:
    def __init__(self, url, game, token=None):
        self.url = url if not token else url + ("&" if "?" in url else "?") + "token=" + token
        self.game = game
        self.handlers = {}
        self.ws = None

    def action(self, name, description, schema=None):
        def wrap(fn):
            self.handlers[name] = (description, schema, fn)
            return fn
        return wrap

    async def send(self, command, data=None):
        msg = {"command": command, "game": self.game}
        if data is not None:
            msg["data"] = data
        await self.ws.send(json.dumps(msg))

    async def context(self, message, silent=False):
        await self.send("context", {"message": message, "silent": silent})

    async def force(self, query, names, state=None, priority="low", silent=False, ephemeral=False):
        data = {"query": query, "action_names": names, "priority": priority, "silent": silent, "ephemeral_context": ephemeral}
        if state:
            data["state"] = state
        await self.send("actions/force", data)

    async def hello(self):
        await self.send("startup")
        actions = []
        for name, (description, schema, _) in self.handlers.items():
            a = {"name": name, "description": description}
            if schema:
                a["schema"] = schema
            actions.append(a)
        if actions:
            await self.send("actions/register", {"actions": actions})

    async def answer(self, data):
        name = data.get("name")
        if name not in self.handlers:
            await self.send("action/result", {"id": data.get("id"), "success": False, "message": "unknown action " + str(name)})
            return
        try:
            args = json.loads(data["data"]) if data.get("data") else {}
            ok, message = await self.handlers[name][2](args)
        except Exception as err:
            ok, message = False, "that didn't work: " + str(err)
        await self.send("action/result", {"id": data.get("id"), "success": ok, "message": message})

    async def run(self, started=None):
        async with websockets.connect(self.url) as ws:
            self.ws = ws
            await self.hello()
            if started:
                asyncio.create_task(started(self))
            async for raw in ws:
                try:
                    msg = json.loads(raw)
                except ValueError:
                    continue
                if msg.get("command") == "action":
                    asyncio.create_task(self.answer(msg.get("data") or {}))
                elif msg.get("command") == "startup":
                    print("connected to", msg["data"]["session"]["displayName"])


if __name__ == "__main__":
    url = sys.argv[1] if len(sys.argv) > 1 else "ws://127.0.0.1:8000"
    app = CinderClient(url, "Example App")

    @app.action("wave", "Wave at whoever is watching.")
    async def wave(args):
        print("she waved")
        return True, "everyone saw the wave"

    async def started(client):
        await client.context("The example app is open. It only has one thing to do: wave.")

    asyncio.run(app.run(started))
