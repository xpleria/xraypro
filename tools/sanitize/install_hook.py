#!/usr/bin/env python3
import subprocess
from pathlib import Path

root = Path(__file__).resolve().parents[2]
subprocess.run(['git', 'config', 'core.hooksPath', 'tools/hooks'], cwd=root, check=True)
print('Installed tools/hooks as core.hooksPath')
