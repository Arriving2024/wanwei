"""Offline checks only. Requires tree-sitter, tree-sitter-swift and openstep-parser."""
from pathlib import Path
import plistlib
from xml.etree import ElementTree
import sys

from openstep_parser import OpenStepDecoder
from tree_sitter import Language, Parser
import tree_sitter_swift

root = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / "apps/apple"
project = root / "WanweiAppleLab.xcodeproj"
src = root / "WanweiAppleLab"

def check(ok, message):
    if not ok:
        raise ValueError(message)

db = OpenStepDecoder.ParseFromString((project / "project.pbxproj").read_text(encoding="utf8"))
items = db["objects"]
target_id, = items[db["rootObject"]]["targets"]
target = items[target_id]
check(target["isa"] == "PBXNativeTarget", "No app target")
scheme = ElementTree.parse(project / "xcshareddata/xcschemes/WanweiAppleLab.xcscheme")
refs = scheme.findall(".//BuildableReference")
check(refs and all(ref.get("BlueprintIdentifier") == target_id for ref in refs), "Invalid scheme")
sources, = [items[k] for k in target["buildPhases"] if items[k]["isa"] == "PBXSourcesBuildPhase"]
members = [items[items[k]["fileRef"]]["path"] for k in sources["files"]]
files = sorted(src.glob("*.swift"))
check(sorted(members) == [p.name for p in files], "Invalid Swift source membership")
parser = Parser(Language(tree_sitter_swift.language()))
for path in files:
    check(not parser.parse(path.read_bytes()).root_node.has_error, f"Swift syntax error in {path.name}")
configs = [items[i] for i in items[target["buildConfigurationList"]]["buildConfigurations"]]
check({c["name"] for c in configs} == {"Debug", "Release"}, "Missing configuration")
for c in configs:
    settings = c["buildSettings"]
    check(settings["TARGETED_DEVICE_FAMILY"] == "1,2", "iPhone or iPad missing")
    info = plistlib.loads((root / settings["INFOPLIST_FILE"]).read_bytes())
    ent = plistlib.loads((root / settings["CODE_SIGN_ENTITLEMENTS"]).read_bytes())
    check(info["CFBundleDisplayName"] == "万维", "Wrong display name")
    check(set(info["WiFiAwareServices"]["_wanwei-lab._tcp"]) == {"Publishable", "Subscribable"}, "Service declaration")
    check(set(ent["com.apple.developer.wifi-aware"]) == {"Publish", "Subscribe"}, "Wi-Fi Aware entitlements")
print(f"PASS {len(files)} Swift files, source membership, scheme, {len(configs)} configurations, plist and entitlements.")
print("Syntax and project structure only. Xcode type checking, signing and physical devices still required.")
