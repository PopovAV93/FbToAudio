"""Appends installed Python packages with their versions and licenses to a notices file."""

import importlib.metadata
import sys


def license_of(metadata):
    expression = metadata.get("License-Expression")
    if expression:
        return expression
    classifiers = [c.removeprefix("License :: ").removeprefix("OSI Approved :: ")
                   for c in metadata.get_all("Classifier") or [] if c.startswith("License ::")]
    if classifiers:
        return "; ".join(classifiers)
    text = (metadata.get("License") or "").strip().splitlines()
    return text[0][:80] if text else "см. dist-info"


def homepage_of(metadata):
    for entry in metadata.get_all("Project-URL") or []:
        label, _, url = entry.partition(",")
        if label.strip().lower() in ("homepage", "source", "repository", "source code"):
            return url.strip()
    return (metadata.get("Home-page") or "").strip()


def main(path):
    rows = []
    for dist in importlib.metadata.distributions():
        metadata = dist.metadata
        rows.append((metadata["Name"], dist.version, license_of(metadata), homepage_of(metadata)))
    rows.sort(key=lambda row: row[0].lower())

    with open(path, "a", encoding="utf-8") as notices:
        notices.write("\n")
        for name, version, license_name, homepage in rows:
            notices.write(f"  {name} {version} — {license_name}\n")
            if homepage:
                notices.write(f"      {homepage}\n")


if __name__ == "__main__":
    main(sys.argv[1])
