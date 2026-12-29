"""Drives a real CModel window through its MCP server, the same way Claude Desktop does (stdio)."""
import base64, json, os, pathlib, queue, struct, subprocess, sys, threading, time, urllib.error, urllib.request, zlib

exe, work = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve()
results = work / "results"
results.mkdir(parents=True, exist_ok=True)
game = work / "SmokeGame"
output = work / "Output"
appdata = pathlib.Path(os.environ["APPDATA"]) / "CModel"


def png(path, color):
    row = b"\0" + bytes(color) * 32
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 32, 32, 8, 2, 0, 0, 0)) +
                     chunk(b"IDAT", zlib.compress(row * 32)) + chunk(b"IEND", b""))


(game / "Config").mkdir(parents=True, exist_ok=True)
(game / "Content" / "Deep").mkdir(parents=True, exist_ok=True)
output.mkdir(exist_ok=True)
(game / "Config" / "DefaultGame.ini").write_text("[/Script/EngineSettings.GeneralProjectSettings]\nProjectName=Smoke Game\nSmokeValue=42\n")
(game / "Content" / "Deep" / "Other.ini").write_text("[Section]\nHello=World\n")
appdata.mkdir(parents=True, exist_ok=True)
(appdata / "AppSettings.json").write_text(json.dumps({
    "OutputDirectory": str(output), "GameDirectory": str(game), "DiscordRpc": 1, "AesReload": 1, "ShowChangelog": False}))

bridge = subprocess.Popen([str(exe), "--mcp-stdio"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
answers = queue.Queue()
threading.Thread(target=lambda: [answers.put(line) for line in bridge.stdout], daemon=True).start()
transcript = open(results / "transcript.txt", "w", encoding="utf-8")
ids = 0


def request(method, params=None, timeout=150):
    global ids
    ids += 1
    bridge.stdin.write(json.dumps({"jsonrpc": "2.0", "id": ids, "method": method, "params": params or {}}) + "\n")
    bridge.stdin.flush()
    answer = json.loads(answers.get(timeout=timeout))
    assert answer["id"] == ids, answer
    assert "error" not in answer, answer
    return answer["result"]


def call(tool, fails=False, **arguments):
    result = request("tools/call", {"name": tool, "arguments": arguments})
    text = "\n".join(x.get("text", "<image>") for x in result["content"])
    transcript.write(f"=== {tool} {json.dumps(arguments)}\n{text}\n\n")
    transcript.flush()
    print(f"{tool} {json.dumps(arguments)} -> {'ERROR ' if result['isError'] else ''}{text[:300]!r}", flush=True)
    assert result["isError"] == fails, f"{tool}: {text}"
    images = [base64.b64decode(x["data"]) for x in result["content"] if x["type"] == "image"]
    return (text, images[0]) if images else text


def wait_ready():
    for _ in range(90):
        status = json.loads(call("get_status"))
        if status.get("Busy") is False:
            return status
        time.sleep(1)
    raise AssertionError("CModel never became ready")


def screenshot(name, **arguments):
    (results / f"{name}.png").write_bytes(call("screenshot", **arguments)[1])


def snapshot(**arguments):
    return call("ui_snapshot", **arguments)


def control(description, **arguments):
    for line in snapshot(**arguments).splitlines():
        if description in line and "[" in line:
            return int(line.split("[")[1].split("]")[0])
    raise AssertionError(f"no control matches {description}")


try:
    info = request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke", "version": "1"}})
    assert info["serverInfo"]["name"] == "cmodel" and info["protocolVersion"] == "2025-06-18"
    tools = request("tools/list")["tools"]
    print(len(tools), "tools:", ", ".join(x["name"] for x in tools))
    assert all(x["inputSchema"]["type"] == "object" and "x-required" not in json.dumps(x) for x in tools)

    # the first call opens the window
    status = wait_ready()
    assert status["Archives"]["Files"] == 2, status
    screenshot("1-start")

    # access control
    config = json.loads((appdata / "mcp.json").read_text())
    url = f"http://localhost:{config['Port']}/mcp"
    body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "ping"}).encode()

    def http(headers):
        try:
            return urllib.request.urlopen(urllib.request.Request(url, body, {"Content-Type": "application/json", **headers}), timeout=10).status
        except urllib.error.HTTPError as e:
            return e.code

    key = {"Authorization": f"Bearer {config['Token']}"}
    assert http({}) == 401 and http({"Authorization": "Bearer nope"}) == 401
    assert http({**key, "Origin": "https://example.com"}) == 403
    assert http(key) == 200

    # browsing
    assert "DefaultGame.ini" in call("search_files", query="default game")
    assert "1 files" in call("search_files", query="other\\.ini$", regex=True)
    assert "[folder]" in call("list_folder", path="SmokeGame")
    call("go_to", fails=True, path="SmokeGame/Content")
    assert "Root folders: SmokeGame" in call("load_archives")
    wait_ready()
    call("go_to", path="SmokeGame/Content/Deep/Other.ini")
    screenshot("2-explorer")

    # reading and saving
    assert "SmokeValue=42" in call("open_asset", path="SmokeGame/Config/DefaultGame.ini")
    assert "Hello=World" in call("open_asset", path="Other.ini", new_tab=True)
    assert "3: SmokeValue=42" in call("read_tab", tab=0, find="smokevalue") or "SmokeValue=42" in call("read_tab", tab=0)
    assert len(json.loads(call("manage_tabs", action="list"))) == 2
    screenshot("3-tab")
    call("open_asset", fails=True, path="DoesNotExist.uasset")
    call("save_tab", content="text", path=str(output / "copy.txt"))
    call("save_tab", fails=True, content="text", path=str(output / "copy.txt"))
    call("save_tab", fails=True, content="text", path=str(output / "copy.bat"))
    assert "Hello=World" in (output / "copy.txt").read_text()
    call("export_assets", type="raw", files=["SmokeGame/Config/DefaultGame.ini"])
    call("export_assets", type="raw", folders=["SmokeGame/Content"])
    assert len(list(output.rglob("*.ini"))) == 2, list(output.rglob("*"))
    call("export_session", action="status")

    # settings
    assert "LastAuthResponse" not in call("get_settings") and config["Token"] not in call("get_settings")
    call("set_settings", settings={"TextureExportFormat": "Tga", "KeepDirectoryStructure": False})
    assert "Tga" in json.dumps(json.loads(call("get_settings", filter="TextureExportFormat"))["TextureExportFormat"]["value"])
    call("set_settings", fails=True, settings={"KeepDirectoryStructure": True, "Nope": 1})
    assert json.loads(call("get_settings", filter="KeepDirectoryStructure"))["KeepDirectoryStructure"] is False
    call("favorite_directories", action="add", name="Deep", path="SmokeGame/Content/Deep")
    call("favorite_directories", action="edit", name="Deep", new_name="Deeper")
    assert "Deeper" not in call("favorite_directories", action="delete", name="Deeper")

    # game data
    call("list_games")
    assert "GAME_UE5_4" in call("list_ue_versions", filter="UE5_4")
    call("aes_keys", action="list")
    call("aes_keys", fails=True, action="set", main_key="0x1234")
    call("mappings", action="status")
    call("backups", action="create")
    backup = json.loads(call("backups", action="list").rsplit("}", 1)[0] + "}")["Backups"][0]["Name"]
    call("load_archives", fails=True, mode="new", backup_file=backup)
    call("load_archives", mode="all")
    wait_ready()
    call("list_archives")

    # images
    png(work / "red.png", (217, 118, 86)); png(work / "blue.png", (0, 0, 255))
    assert "69x32" in call("merge_images", images=[str(work / "red.png"), str(work / "blue.png")], output=str(output / "merged.png"))
    call("audio_player", action="status")

    # interface
    call("open_window", window="settings")
    screenshot("4-settings", window="Settings")
    snapshot(window="Settings")
    call("close_window", window="Settings")
    call("open_window", window="claude")
    screenshot("5-claude", window="Claude")
    assert config["Token"] not in snapshot(window="Claude")
    call("close_window", window="Claude")
    call("open_window", window="about")
    time.sleep(1)
    screenshot("6-about", window="About")
    call("close_window", window="About")
    call("open_window", window="search")
    box = control("text box", window="Search")
    call("ui_action", control=box, action="set_value", value="other")
    screenshot("7-search", window="Search")
    call("close_window", window="Search")
    call("ui_action", control=control('menu item "Help"'), action="click")
    assert "About CModel" in snapshot(filter="About")
    call("window_input", action="key", keys="Escape")
    call("window_input", fails=True, action="key", keys="Win+R")
    call("get_log")

    # restarting keeps the connection usable
    call("app_control", action="restart")
    time.sleep(5)
    assert wait_ready()["Archives"]["Files"] == 2
    assert "Tga" in call("get_settings", filter="TextureExportFormat")
    call("app_control", action="close")
    time.sleep(4)
    print("All good")
finally:
    transcript.close()
    for log in output.rglob("CModel-Log*.log"):
        (results / log.name).write_bytes(log.read_bytes())
    bridge.kill()
    subprocess.run(["taskkill", "/IM", "CModel.exe", "/F"], capture_output=True)
