from pathlib import Path
import zipfile

root = Path(__file__).resolve().parent
with zipfile.ZipFile(root / 'CodexMetricsExtension-windows-x64.zip', 'w', zipfile.ZIP_DEFLATED) as archive:
    for path in sorted(root.rglob('*')):
        if not path.is_file() or any(part in {'.git', '__pycache__'} for part in path.relative_to(root).parts):
            continue
        if path.suffix in {'.zip', '.pyc'} or (path.parent.name == 'bin' and path.name != 'CodexMetricsExtension.exe'):
            continue
        archive.write(path, path.relative_to(root))
print('Created CodexMetricsExtension-windows-x64.zip')
