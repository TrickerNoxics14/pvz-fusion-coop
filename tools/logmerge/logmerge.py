"""CLI entry: python -I tools/logmerge/logmerge.py a.jsonl b.jsonl [-o out] [--around N]
Thin wrapper; the implementation and documentation live in logmerge_core.py."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from logmerge_core import main  # noqa: E402

if __name__ == "__main__":
    sys.exit(main())
