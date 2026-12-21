"""Verify the unsigned MSIX against the checkout and version policy."""
from hashlib import sha256
from pathlib import Path
import csv
import sys
import xml.etree.ElementTree as ET
import zipfile

app = Path('src/HazeRun')
policy = ET.parse('src/Directory.Build.props')
version = policy.findtext('.//HazeRunPackageVersion')
arch = sys.argv[1].lower()
packages = [p for p in (app/'AppPackages').rglob('*.msix')
            if p.name.lower() == f'hazerun_{version}_{arch}.msix']
assert len(packages) == 1, packages
package = packages[0]
with zipfile.ZipFile(package) as z:
    assert z.testzip() is None
    manifest = ET.fromstring(z.read('AppxManifest.xml'))
    ident = manifest.find('{*}Identity').attrib
    assert ident['Name'] == 'AryanDas.HazeRun' and ident['Publisher'] == 'CN=Aryan Das'
    assert ident['Version'] == version and ident['ProcessorArchitecture'].lower() == arch
    names = {name.lower(): name for name in z.namelist()}
    assert len(names) == len(z.namelist())
    for name in names:
        assert not name.endswith(('.db', '.pfx', '.key', '.qcow2', '.vhdx', '.iso', '.log', '.pem', '.p12', '.pdb', '.p7x'))
        assert not name.startswith(('tests/', 'out/', 'guest/'))
    assert {'hazerun.exe', 'hazerun.dll', 'hazerun.core.dll', 'license.txt'} <= names.keys()
    files = {'Scripts/hazerun.py': Path('guest/hazerun.py'),
             'Scripts/HyperV.ps1': app/'Scripts/HyperV.ps1',
             'Scripts/VerifyIndex.java': Path('src/HazeRun.Core/Scripts/VerifyIndex.java')}
    for item in (app/'Data').glob('*'):
        files['Data/'+item.name] = item
    with (app/'Data/assets.csv').open(encoding='utf-8-sig') as inventory:
        for row in csv.DictReader(inventory):
            data = z.read(names[row['Path'].lower()])
            if row['Path'].endswith('.svg'):
                assert sha256(data.replace(b'\r\n', b'\n')).hexdigest() == row['SHA256'].lower(), row
            else:
                assert sha256(data).hexdigest() == row['SHA256'].lower(), row
    for name, path in files.items():
        assert z.read(names[name.lower()]) == path.read_bytes(), name
    deps = [d.attrib for d in manifest.findall('.//{*}PackageDependency')]
    assert any(d['Name'].startswith('Microsoft.WindowsAppRuntime') and d['MinVersion'] for d in deps), deps
    assert any(p.get('Name') == 'hazerun' for p in manifest.findall('.//{*}Protocol'))
    print('PASS unsigned payload', ident, deps)
    print(package, sha256(package.read_bytes()).hexdigest())
