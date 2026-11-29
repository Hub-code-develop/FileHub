#!/usr/bin/env python3
"""Generates Contents/Info.plist for the FileHub .app bundle.

CFBundleDocumentTypes and the imported UTI declarations are derived from
src/FileHub.Desktop/Assets/DocumentTypes.json — the same file the app reads at runtime when it
registers itself. Editing the manifest is therefore enough to change both sides.

Usage: make_plist.py <manifest.json> <version> <out.plist> [icon-name]
"""
import json
import plistlib
import sys

BUNDLE_ID = "hub.code.FileHub"


def main() -> int:
    if len(sys.argv) < 4:
        print(__doc__, file=sys.stderr)
        return 2

    manifest_path, version, out_path = sys.argv[1:4]
    icon_name = sys.argv[4] if len(sys.argv) > 4 else None

    with open(manifest_path, encoding="utf-8") as handle:
        manifest = json.load(handle)

    document_types = [
        {
            "CFBundleTypeName": entry["name"],
            "CFBundleTypeRole": entry.get("role", "Editor"),
            "LSHandlerRank": entry.get("rank", "Alternate"),
            "LSItemContentTypes": entry.get("utis", []),
            "CFBundleTypeExtensions": [ext.lstrip(".") for ext in entry.get("extensions", [])],
        }
        for entry in manifest.get("types", [])
    ]

    imported = [
        {
            "UTTypeIdentifier": entry["identifier"],
            "UTTypeDescription": entry.get("description", entry["identifier"]),
            "UTTypeConformsTo": entry.get("conformsTo", ["public.data"]),
            "UTTypeTagSpecification": {"public.filename-extension": entry.get("extensions", [])},
        }
        for entry in manifest.get("importedUtis", [])
    ]

    plist = {
        "CFBundleInfoDictionaryVersion": "6.0",
        "CFBundleName": "FileHub",
        "CFBundleDisplayName": "FileHub",
        "CFBundleIdentifier": BUNDLE_ID,
        "CFBundleExecutable": "FileHub.launcher",
        "CFBundlePackageType": "APPL",
        "CFBundleVersion": version,
        "CFBundleShortVersionString": version,
        "LSMinimumSystemVersion": "11.0",
        "LSApplicationCategoryType": "public.app-category.utilities",
        "NSHighResolutionCapable": True,
        "NSHumanReadableCopyright": "Copyright © 2026 Hub.code",
        "CFBundleDocumentTypes": document_types,
        "CFBundleURLTypes": [
            {
                "CFBundleURLName": BUNDLE_ID,
                "CFBundleTypeRole": "Viewer",
                "CFBundleURLSchemes": [manifest.get("urlScheme", "filehub")],
            }
        ],
    }

    if imported:
        plist["UTImportedTypeDeclarations"] = imported
    if icon_name:
        plist["CFBundleIconFile"] = icon_name

    with open(out_path, "wb") as handle:
        plistlib.dump(plist, handle, sort_keys=False)

    print(out_path)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
