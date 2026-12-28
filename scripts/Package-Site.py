"""Build a static, subdirectory-safe site. Neither export nor upload any local installers."""
import hashlib
from pathlib import Path
import re
import stat
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
SITE = ROOT / 'site'
SELECTION = (
    'index.html', 'site.js', 'style.css', 'mark.svg', 'valley.svg',
    'media/home50.png', 'media/windows.png', 'media/windows-cast.png', 'media/android-0.5.0-qr.png',
)
RELEASE = 'https://github.com/Arriving2024/wanwei/releases/download/v0.5.0-beta.1/'
PUBLIC_FILES = ('wanwei-android-0.5.0-preview.apk', 'wanwei-windows-0.5.0-win-x64.zip', 'SHA256SUMS.txt')
def package(destination):
    destination = Path(destination)
    if destination.resolve().is_relative_to(SITE.resolve()):
        raise ValueError('Select an output location outside the site directory')
    actual = {file.relative_to(SITE).as_posix() for file in SITE.rglob('*') if file.is_file()}
    if set(SELECTION) != actual:
        raise ValueError(f'Unexpected site contents: {actual ^ set(SELECTION)}')
    data = {}
    for name in SELECTION:
        file = SITE / name
        if file.is_symlink() or not file.resolve().is_relative_to(SITE.resolve()):
            raise ValueError(name)
        content = file.read_bytes()
        if name.endswith('.png'):
            if not content.startswith(b'\x89PNG\r\n\x1a\n'):
                raise ValueError('Invalid image')
        else:
            text = content.decode('utf-8')
            if name == 'index.html':
                for filename in PUBLIC_FILES:
                    link = f'href="{RELEASE}{filename}"'
                    if text.count(link) != 1:
                        raise ValueError(f'Check public release asset {filename}')
                    text = text.replace(link, '')
            if re.search(r'(?i)(?:file:/{2}|[a-z]:[\\/]Users[\\/]|data-channel="local"|[.](?:apk|exe|zip)["#?]|PRIVATE KEY|github_pat_[a-zA-Z0-9_]{30,})',text):
                raise ValueError(f'Unexpected private or offline references in {name}')
        data[name] = content
    if b'data-channel="public"' not in data['index.html'] or b'/releases/tag/v0.5.0-beta.1' not in data['index.html']:
        raise ValueError('Validate the public release link before packaging')
    destination.parent.mkdir(parents=True,exist_ok=True)
    with ZipFile(destination, 'w', ZIP_DEFLATED, compresslevel=9) as out:
        for name,content in data.items():
            out.writestr(name,content)
    with ZipFile(destination) as archive:
        if archive.testzip() or set(archive.namelist())!=set(data):
            raise ValueError('Invalid site ZIP')
        for entry in archive.infolist():
            if stat.S_ISLNK(entry.external_attr>>16) or archive.read(entry)!=data[entry.filename]:
                raise ValueError(entry.filename)
    print('Verified static package',len(data),'files, SHA-256',hashlib.sha256(destination.read_bytes()).hexdigest())

if __name__=='__main__':
    package(ROOT/'artifacts/wanwei-site-0.5.0-beta.1.zip')
