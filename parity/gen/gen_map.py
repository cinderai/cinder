import ast
import glob
import os
import re
import sys

ROOT = sys.argv[1]

HOME = {
    "config": ("Config", "Cinder.Core", "src/Cinder.Core/Data/Config.cs", "P0"),
    "db": ("Db", "Cinder.Core", "src/Cinder.Core/Data/Memory.cs", "P0"),
    "memory": ("Mind", "Cinder.Core", "src/Cinder.Core/Memory/Mind.cs", "P1"),
    "feedback": ("Feedback", "Cinder.Core", "src/Cinder.Core/Memory/Feedback.cs", "P1"),
    "vibe": ("Vibe", "Cinder.Core", "src/Cinder.Core/Memory/Vibe.cs", "P1"),
    "refs": ("Refs", "Cinder.Core", "src/Cinder.Core/Memory/Refs.cs", "P1"),
    "mentions": ("Mentions", "Cinder.Core", "src/Cinder.Core/Memory/Mentions.cs", "P1"),
    "web_favs": ("Favs", "Cinder.Web", "src/Cinder.Web/DashFavs.cs", "P1"),
    "web_refs": ("Dash", "Cinder.Web", "src/Cinder.Web/DashRefs.cs", "P1"),
    "safety_terms": ("SafetyTerms", "Cinder.Core", "src/Cinder.Core/Safety/SafetyTerms.cs", "P0"),
    "train_clean": ("TrainClean", "Cinder.Core", "src/Cinder.Core/Train/TrainClean.cs", "P2"),
    "llm": ("Llm", "Cinder.Core", "src/Cinder.Core/Clients/Llm.cs", "P3"),
    "services": ("Services", "Cinder.Core", "src/Cinder.Core/Clients/Services.cs", "P3"),
    "gpu": ("GpuManager", "Cinder.Core", "src/Cinder.Core/Clients/GpuManager.cs", "P3"),
    "decide": ("Decider", "Cinder.Core", "src/Cinder.Core/Brain/Decider.cs", "P3"),
    "agent": ("Agent", "Cinder.Core", "src/Cinder.Core/Brain/Agent.cs", "P3"),
    "progress": ("Progress", "Cinder.Core", "src/Cinder.Core/Brain/Progress.cs", "P3"),
    "screen": ("Screen", "Cinder.Core", "src/Cinder.Core/Tools/Screen.cs", "P3"),
    "main": ("Program", "Cinder.Host", "src/Cinder.Host/Program.cs", "P3"),
    "tools": ("Tools", "Cinder.Core", "src/Cinder.Core/Tools/Tools.cs", "P4"),
    "shell": ("Shell", "Cinder.Core", "src/Cinder.Core/Tools/Shell.cs", "P4"),
    "desktop": ("Desktop", "Cinder.Core", "src/Cinder.Core/Tools/Desktop.cs", "P4"),
    "profiles": ("Profiles", "Cinder.Core", "src/Cinder.Core/Tools/Profile.cs", "P4"),
    "webtools": ("WebTools", "Cinder.Core", "src/Cinder.Core/Tools/WebTools.cs", "P4"),
    "core": ("CinderCore", "Cinder.Core", "src/Cinder.Core/Brain/CinderCore.cs", "P5"),
    "train_export": ("TrainExport", "Cinder.Core", "src/Cinder.Core/Train/TrainExport.cs", "P5"),
    "train_gate": ("TrainGate", "Cinder.Core", "src/Cinder.Core/Train/TrainGate.cs", "P5"),
    "train_lora": ("(stays Python, run as a subprocess)", "-", "train_lora.py", "P5"),
    "web_train": ("Dash", "Cinder.Web", "src/Cinder.Web/DashTraining.cs", "P5"),
    "bot": ("Bot", "Cinder.Discord", "src/Cinder.Discord/CinderClient.cs", "P6"),
    "gate": ("Gate", "Cinder.Discord", "src/Cinder.Discord/Gate.cs", "P6"),
    "web_live": ("DiscordLive", "Cinder.Discord", "src/Cinder.Discord/DiscordLive.cs", "P6"),
    "voice": ("Voice", "Cinder.Core", "src/Cinder.Core/Voice/Voice.cs", "P7"),
    "web": ("WebMod", "Cinder.Core + Cinder.Web", "src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs", "P8"),
    "web_api": ("Dash", "Cinder.Web", "src/Cinder.Web/Dash.cs", "P8"),
    "web_ui": ("WebUi", "Cinder.Web", "src/Cinder.Web/WebUi.cs", "P8"),
}

RENAME = {
    ("core", "Cinder"): "CinderCore",
    ("desktop", "Runner"): "DesktopRunner",
    ("shell", "Runner"): "ShellRunner",
    ("train_gate", "State"): "TrainState",
    ("web_train", "Job"): "TrainJob",
    ("web_train", "TrainingRoutes"): "Dash (partial, DashTraining.cs)",
    ("web_refs", "RefRoutes"): "Dash (partial, DashRefs.cs)",
    ("web_favs", "FavRoutes"): "Dash (partial, DashFavs.cs)",
    ("webtools", "Text"): "HtmlText",
    ("services", "TTSClient"): "TtsClient",
    ("llm", "LLMError"): "LlmError",
    ("profiles", "Account"): "Cinder.Discord.DiscordAccount",
    ("gate", "VerifyView"): "Cinder.Discord.VerifyButton",
    ("gate", "ConsentView"): "Cinder.Discord.ConsentButtons",
    ("voice", "DiscordLink"): "Cinder.Discord.DiscordLink",
    ("voice", "Dave"): "Cinder.Discord.Dave",
    ("web_api", "Fail"): "Cinder.Web.Fail",
}

SPLIT = {
    "tools": {"P2": {"normal", "has_slur", "squash", "echoes", "words", "parrots", "check_send", "clean_text", "replace_arg"}, "file": "src/Cinder.Core/Tools/ToolsText.cs"},
    "core": {"P2": {"format_line", "squeeze", "voice_wish", "squash_text", "asked", "as_theirs"}, "file": "src/Cinder.Core/Brain/CoreText.cs"},
    "voice": {"P2": {"plain", "tagged", "speakable", "sentences", "urgent", "addressed"}, "file": "src/Cinder.Core/Voice/VoiceText.cs"},
    "profiles": {"P2": {"plain", "check_text", "short"}, "file": "src/Cinder.Core/Tools/GuardsText.cs"},
    "shell": {"P2": {"blocked", "tidy"}, "file": "src/Cinder.Core/Tools/GuardsText.cs"},
    "desktop": {"P2": {"short", "squeeze", "parse_tsv", "span", "find_text", "nearest", "parse_windows", "check_combo"}, "file": "src/Cinder.Core/Tools/GuardsText.cs"},
    "webtools": {"P2": {"sniff", "is_url", "switch_on", "switch_command", "web_command", "html_text", "Text"},
                 "P3": {"public", "system_resolve", "check_url", "GuardResolver", "Page", "Fetcher", "get_image", "DdgsSearch", "WebTools", "WebError"},
                 "file": "src/Cinder.Core/Tools/GuardsText.cs", "file_P3": "src/Cinder.Core/Tools/WebTools.cs"},
    "memory": {"P5": {"Reflector", "Busy"}, "file": "src/Cinder.Core/Memory/Reflector.cs"},
    "web": {"P2": {"Redactor", "blocked_reason"}, "file": "src/Cinder.Core/Web/Redactor.cs"},
}

REGEX_TO_P2 = {"tools", "core", "voice", "profiles", "shell", "desktop", "webtools", "web"}

DISCORD_ONLY = {("voice", "count_dave_ops"), ("voice", "guard_decode"), ("voice", "patch_dave"), ("voice", "shutdown_voice"), ("voice", "drop_stale_voice"),
                ("voice", "discord_connector"), ("voice", "debug_logging"), ("voice", "unpad")}


def pascal(name):
    name = name.strip("_")
    if name.isupper() or re.match(r"^[A-Z0-9_]+$", name):
        parts = name.lower().split("_")
    else:
        parts = name.split("_")
    return "".join(p[:1].upper() + p[1:] for p in parts if p)


DASH = {
    "P1": ("src/Cinder.Web/DashMemory.cs", {"memory_tab", "fact_fields", "safe_text", "fact_add", "fact_id", "fact_edit", "fact_delete", "summary_edit", "summary_clear",
            "reflect_now", "fact_wipe", "backup_list", "back_up", "write_file", "file_name", "persona_tab", "persona_diff", "persona_save", "persona_reload",
            "persona_revert", "about_names", "pick_about", "clear_notes", "memory_info"}),
    "P2": ("src/Cinder.Web/DashTools.cs", {"tools_tab", "check_slur", "check_echo", "rates"}),
    "P4": ("src/Cinder.Web/DashImages.cs", {"profile_tab", "profile_run", "profile_status", "profile_bio", "profile_pronouns", "profile_username", "profile_picture",
            "keep_image", "read_file", "images_tab", "gallery_file", "image_make", "image_post", "image_use", "Gallery", "read_negative"}),
    "P5": ("src/Cinder.Web/DashTraining.cs", {"read_training", "training_count"}),
    "P6": ("src/Cinder.Web/DashServer.cs", {"server_tab", "server_ping", "server_setup", "server_undo", "gate_changes", "members", "gate_info"}),
    "P7": ("src/Cinder.Web/DashVoice.cs", {"tune", "tune_from", "voice_tab", "voice_join", "voice_leave", "voice_speak", "run_speak", "voice_preview", "voice_tune", "voice_tags", "voice_info"}),
}


def dash_owner(name):
    for who, (f, names) in DASH.items():
        if name in names:
            return who, f
    return None


def owner_of(mod, name):
    base = HOME[mod][3]
    split = SPLIT.get(mod)
    if split:
        for who, names in split.items():
            if not who.startswith("file") and name in names:
                return who, split.get("file_" + who, split["file"])
    return base, HOME[mod][2]


rows = []
for path in sorted(glob.glob(os.path.join(ROOT, "*.py"))):
    mod = os.path.basename(path)[:-3]
    if mod not in HOME:
        continue
    tree = ast.parse(open(path).read())
    home, ns, file, owner = HOME[mod]
    funcs = {n.name for n in tree.body if isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef))}
    for node in tree.body:
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
            if node.name.startswith("__"):
                continue
            who, f = owner_of(mod, node.name)
            target = "%s.%s" % (home, pascal(node.name))
            if (mod, node.name) in DISCORD_ONLY:
                target = "Cinder.Discord.VoiceConnect.%s" % pascal(node.name)
                f = "src/Cinder.Discord/Voice/VoiceLink.cs"
            rows.append((mod, node.name + "()", target, f, who))
        elif isinstance(node, ast.ClassDef):
            who, f = owner_of(mod, node.name)
            if mod == "web_api" and dash_owner(node.name):
                who, f = dash_owner(node.name)
            cname = RENAME.get((mod, node.name), node.name)
            rows.append((mod, "class " + node.name, cname, f, who))
            for item in node.body:
                if isinstance(item, (ast.FunctionDef, ast.AsyncFunctionDef)) and (not item.name.startswith("_") or item.name == "__init__" or item.name == "__call__"):
                    m = "ctor" if item.name == "__init__" else ("Invoke" if item.name == "__call__" else pascal(item.name))
                    w, ff = (dash_owner(item.name) or (who, f)) if mod == "web_api" and node.name == "Dash" else (who, f)
                    rows.append((mod, "%s.%s()" % (node.name, item.name), "%s.%s" % (cname.split(" ")[0], m), ff, w))
        elif isinstance(node, ast.Assign):
            for t in node.targets:
                if isinstance(t, ast.Name) and re.match(r"^[A-Z][A-Z0-9_]*$", t.id):
                    who, f = owner_of(mod, t.id)
                    if mod in REGEX_TO_P2 and "compile" in ast.dump(node.value):
                        who, f = "P2", SPLIT.get(mod, {}).get("file", f)
                    if mod == "profiles" and who == "P4":
                        f = "src/Cinder.Core/Tools/Profile.cs"
                    name = pascal(t.id)
                    if t.id.lower() in funcs:
                        name += "Re" if "compile" in ast.dump(node.value) or "words" in ast.dump(node.value) else "Set"
                    rows.append((mod, t.id, "%s.%s" % (home, name), f, who))

print("| Python | name | C# | file | owner |")
print("|---|---|---|---|---|")
for mod, name, target, f, who in rows:
    print("| %s.py | `%s` | `%s` | %s | %s |" % (mod, name, target, f, who))
