#!/usr/bin/env python3
"""Checks alerts.yaml without Prometheus: structure, runbook files, and that COVE exports every metric a rule names."""
import pathlib
import re
import sys

import yaml

here = pathlib.Path(__file__).resolve().parent
root = here.parent.parent
source = (root / "src/Cove.Data/Telemetry/CoveMetrics.cs").read_text(encoding="utf-8")
gauges = set(re.findall(r'\["(cove_[a-z0-9_]+)"\] = "', source))
counters = set(re.findall(r'CreateCounter<long>\("(cove_[a-z0-9_]+)"', source))
histograms = set(re.findall(r'= Histogram\("(cove_[a-z0-9_]+)"', source))
exported = gauges | counters | {h + s for h in histograms for s in ("_bucket", "_sum", "_count")}

errors, names = [], []
document = yaml.safe_load((here / "alerts.yaml").read_text(encoding="utf-8"))
if set(document) != {"groups"}:
    errors.append("the top level holds groups only")
for group in document["groups"]:
    if set(group) - {"name", "interval", "rules"}:
        errors.append(f"group {group.get('name')}: unknown keys")
    for rule in group["rules"]:
        name = rule.get("alert", "?")
        names.append(name)
        if set(rule) - {"alert", "expr", "for", "labels", "annotations"}:
            errors.append(f"{name}: unknown keys")
        if not isinstance(rule.get("expr"), str):
            errors.append(f"{name}: no expression")
            continue
        if "for" in rule and not re.fullmatch(r"\d+[smhd]", str(rule["for"])):
            errors.append(f"{name}: 'for' is not a duration")
        if rule.get("labels", {}).get("severity") not in ("info", "warning", "critical"):
            errors.append(f"{name}: severity is info, warning or critical")
        annotations = rule.get("annotations", {})
        if not annotations.get("summary"):
            errors.append(f"{name}: no summary")
        if not (root / annotations.get("runbook", "missing")).is_file():
            errors.append(f"{name}: runbook file not found")
        used = set(re.findall(r"\bcove_[a-z0-9_]+", rule["expr"]))
        if not used:
            errors.append(f"{name}: names no COVE metric")
        errors += [f"{name}: {metric} is not exported" for metric in sorted(used - exported)]
if len(names) != len(set(names)):
    errors.append("alert names repeat")
for error in errors:
    print("alerts: " + error, file=sys.stderr)
print(f"alerts: {len(names)} rules, {len(exported)} exported names, {len(errors)} errors")
sys.exit(1 if errors else 0)
