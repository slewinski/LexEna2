"""Preserve source OOXML features unsupported by the artifact-tool round trip."""
import copy
import hashlib
import io
import json
from pathlib import Path
from zipfile import ZipFile
from lxml import etree as ET

ROOT = Path(r'E:\LexEna2\Tmp\ImportArtifactAudit')
source = ROOT / 'original.xlsx.backup'
target = Path(r'E:\LexEna2\outputs\import-audit-20261113\Egzekucja bezskuteczna 01.xlsx')
audit = json.loads((ROOT / 'audit.json').read_text(encoding='utf-8-sig'))
assert hashlib.sha256(source.read_bytes()).hexdigest() == audit['initialWorkbookSha256']
NS = {'s': 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'}
sheet_path = 'xl/worksheets/sheet1.xml'
with ZipFile(source) as old, ZipFile(target) as generated:
    before = ET.fromstring(old.read(sheet_path))
    after = ET.fromstring(generated.read(sheet_path))
    # Keep the original namespace declarations, view, dimension, format and margins.
    result = copy.deepcopy(before)
    result.find('s:dimension', NS).set('ref', 'A1:Z102')
    for name in ('cols', 'sheetData'):
        replacement = copy.deepcopy(after.find('s:' + name, NS))
        result.replace(result.find('s:' + name, NS), replacement)
    for col in result.findall('s:cols/s:col', NS):
        start, end = int(col.get('min')), int(col.get('max'))
        if end <= 25:
            original = next(c for c in before.findall('s:cols/s:col', NS)
                            if int(c.get('min')) <= start and int(c.get('max')) >= end)
            if 'bestFit' in original.attrib:
                col.set('bestFit', original.get('bestFit'))
    old_rows = {r.get('r'): r for r in before.findall('s:sheetData/s:row', NS)}
    for row in result.findall('s:sheetData/s:row', NS):
        for key, value in old_rows[row.get('r')].attrib.items():
            if key != 's':
                row.set(key, '1:26' if key == 'spans' else value)
    added_rules = [c for c in after.findall('s:conditionalFormatting', NS)
                   if c.get('sqref') == 'Z3:Z102']
    assert len(added_rules) == 1
    result.insert(result.index(result.find('s:pageMargins', NS)), copy.deepcopy(added_rules[0]))
    replacements = {
        sheet_path: ET.tostring(result, encoding='UTF-8', xml_declaration=True, standalone=True),
        'xl/styles.xml': generated.read('xl/styles.xml'),
        'xl/sharedStrings.xml': generated.read('xl/sharedStrings.xml'),
    }
    buffer = io.BytesIO()
    with ZipFile(buffer, 'w') as final:
        for entry in old.infolist():
            final.writestr(copy.copy(entry), replacements.get(entry.filename, old.read(entry.filename)))
    final_bytes = buffer.getvalue()
    with ZipFile(io.BytesIO(final_bytes)) as check:
        assert check.testzip() is None
        for name in old.namelist():
            if name not in replacements:
                assert check.read(name) == old.read(name), name
target.write_bytes(final_bytes)
print(json.dumps({'saved': str(target), 'size': len(final_bytes),
                  'changedPackageParts': list(replacements),
                  'allOtherPackagePartsByteIdentical': True}, ensure_ascii=False))
