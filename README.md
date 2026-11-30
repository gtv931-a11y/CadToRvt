# CAD Block Family Placer (Revit 2026)

An Autodesk Revit 2026 add-in built in C# (`.NET`) that reads a linked CAD file in a section view to place family instances based on CAD blocks, align their rotation to inserted block orientations, and track placement history across the model.

## Key Features

* **Section CAD Block Detection**: Reads a linked CAD file within the active section view to locate inserted blocks.
* **Automated Family Placement**: Places Revit family instances at detected CAD block locations for faster model coordination.
* **Rotation Alignment**: Adjusts family rotation to match the orientation/alignment of the inserted CAD blocks.
* **Placement History Tracking**: Maintains a history log to track which blocks/elements have already been placed in the model and prevent duplicates.
