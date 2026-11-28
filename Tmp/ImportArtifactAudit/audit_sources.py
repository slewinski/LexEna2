from collections import Counter, defaultdict
from datetime import datetime, timedelta, timezone
from decimal import Decimal, InvalidOperation
from hashlib import sha256
from io import BytesIO, StringIO
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import contextlib
import json
import logging
import re

from pypdf import PdfReader

SOURCE = Path(r'E:\EOB\BEK-Błąd')
WORKBOOK = SOURCE / 'Egzekucja bezskuteczna 01.xlsx'
ARCHIVE = SOURCE / 'Egzekucja bezskuteczna 01a.zip'
FOLDER = SOURCE / 'Egzekucja bezskuteczna 01a'
LOG = SOURCE / 'LexEnaLog.txt'
OUTPUT = Path(r'E:\LexEna2\Tmp\ImportArtifactAudit\audit.json')
NS = {'s': 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'}
SIGNATURE = re.compile(r'^[A-Z]{1,7}-\d{1,5}/\d{4}$')


def normalize(value):
    return re.sub(r'\s+', '', str(value)).upper()


def pdf_signature(name):
    return re.sub(r'[-_]([0-9]{4})$', r'/\1', normalize(PurePosixPath(name).stem))


def digest(data):
    return sha256(data).hexdigest()


def valid_date(cell, date1904=False):
    if not cell or not cell['value']:
        return None
    value = cell['value']
    if cell['type'] == 'n':
        try:
            base = datetime(1904, 1, 1) if date1904 else datetime(1899, 12, 30)
            return base + timedelta(days=float(value))
        except (ValueError, OverflowError):
            return None
    for fmt in ('%Y-%m-%d', '%d.%m.%Y', '%d/%m/%Y', '%d-%m-%Y', '%Y-%m-%dT%H:%M:%S'):
        try:
            return datetime.strptime(value, fmt)
        except ValueError:
            pass
    return None


workbook_bytes = WORKBOOK.read_bytes()
with ZipFile(BytesIO(workbook_bytes)) as z:
    sst = ET.fromstring(z.read('xl/sharedStrings.xml'))
    strings = [''.join(n.itertext()) for n in sst]
    book = ET.fromstring(z.read('xl/workbook.xml'))
    bookprops = book.find('s:workbookPr', NS)
    date1904 = bookprops is not None and bookprops.get('date1904') in ('1', 'true')
    sheet = ET.fromstring(z.read('xl/worksheets/sheet1.xml'))
    rows = []
    headers = []
    for element in sheet.findall('s:sheetData/s:row', NS):
        number = int(element.get('r'))
        cells = {}
        for cell in element:
            val = cell.find('s:v', NS)
            val = '' if val is None else (val.text or '')
            kind = cell.get('t', 'n')
            if kind == 's':
                val = strings[int(val)]
            elif kind == 'inlineStr':
                val = ''.join(cell.find('s:is', NS).itertext())
            col = re.sub(r'\d+', '', cell.get('r'))
            cells[col] = {'reference': cell.get('r'), 'value': val, 'type': kind, 'style': cell.get('s')}
        if number < 3:
            headers.append({'row': number, 'cells': cells})
        elif any(c['value'] for c in cells.values()):
            rows.append({'row': number, 'cells': cells})
    workbook_layout = {
        'sheetName': book.find('s:sheets/s:sheet', NS).get('name'),
        'dimension': sheet.find('s:dimension', NS).get('ref'),
        'merges': [x.get('ref') for x in sheet.findall('s:mergeCells/s:mergeCell', NS)],
        'columns': [x.attrib for x in sheet.findall('s:cols/s:col', NS)],
        'sheetFormatPr': sheet.find('s:sheetFormatPr', NS).attrib,
        'headers': headers,
        'printAreaNames': [{'name': x.get('name'), 'value': x.text} for x in book.findall('s:definedNames/s:definedName', NS)],
        'rowAttributes': [{'row': int(x.get('r')), 'height': x.get('ht'), 'customHeight': x.get('customHeight')} for x in sheet.findall('s:sheetData/s:row', NS)],
    }

log_text = LOG.read_text(encoding='utf-8-sig')
log_ok = []
for lineno, line in enumerate(log_text.splitlines(), 1):
    match = re.search(r'Import OK:\s+(\S+\.pdf)\s+([A-Za-z]+-\d+/\d{4})', line)
    if match:
        log_ok.append({'line': lineno, 'pdf': match.group(1), 'signature': normalize(match.group(2))})
log_by_signature = defaultdict(list)
for record in log_ok:
    log_by_signature[record['signature']].append(record)

folder_files = {f.relative_to(FOLDER).as_posix(): f for f in FOLDER.rglob('*') if f.is_file()}
pdfs = []
non_pdf_entries = []
archive_names = []
with ZipFile(ARCHIVE) as z:
    for entry in z.infolist():
        if entry.is_dir():
            continue
        archive_names.append(entry.filename)
        if not entry.filename.lower().endswith('.pdf'):
            non_pdf_entries.append(entry.filename)
            continue
        item = {'name': entry.filename, 'size': entry.file_size, 'compressedSize': entry.compress_size,
                'crc': '{:08x}'.format(entry.CRC), 'normalizedSignature': pdf_signature(entry.filename),
                'signatureValid': bool(SIGNATURE.fullmatch(pdf_signature(entry.filename))), 'issues': []}
        try:
            data = z.read(entry)
            item['crcValid'] = True
            item['sha256'] = digest(data)
        except Exception as exc:
            item.update({'crcValid': False, 'sha256': None, 'readError': str(exc)})
            item['issues'].append('Błąd odczytu lub sumy CRC w archiwum ZIP')
            data = b''
        item['headerValid'] = data[:1024].find(b'%PDF-') >= 0
        item['eofPresent'] = b'%%EOF' in data[-4096:]
        item['pageCount'] = None
        item['containerReadable'] = False
        if not data:
            item['issues'].append('Pusty plik PDF (0 bajtów)')
        else:
            if not item['headerValid']:
                item['issues'].append('Brak nagłówka PDF')
            if not item['eofPresent']:
                item['issues'].append('Brak znacznika końca PDF')
            try:
                reader = PdfReader(BytesIO(data), strict=True)
                item['encrypted'] = reader.is_encrypted
                item['pageCount'] = len(reader.pages)
                item['containerReadable'] = item['pageCount'] > 0
                if not item['containerReadable']:
                    item['issues'].append('PDF nie zawiera stron')
            except Exception as exc:
                item['containerError'] = str(exc)
                item['issues'].append('Nie można odczytać struktury PDF: ' + str(exc))
        extracted = folder_files.get(entry.filename)
        item['extractedFileExists'] = extracted is not None
        if extracted is None:
            item['issues'].append('Brak pliku w rozpakowanym folderze')
            item['extractedEqualsZip'] = False
        else:
            extracted_bytes = extracted.read_bytes()
            item['extractedSize'] = len(extracted_bytes)
            item['extractedSha256'] = digest(extracted_bytes)
            item['extractedEqualsZip'] = len(extracted_bytes) == entry.file_size and item['extractedSha256'] == item['sha256']
            if not item['extractedEqualsZip']:
                item['issues'].append('Plik w folderze różni się od pliku w ZIP')
        pdfs.append(item)

pdf_by_signature = defaultdict(list)
for pdf in pdfs:
    pdf_by_signature[pdf['normalizedSignature']].append(pdf)
rows_by_signature = defaultdict(list)
for row in rows:
    rows_by_signature[normalize(row['cells'].get('B', {}).get('value', ''))].append(row['row'])

output_rows = []
date_issues = []
cost_issues = []
for row in rows:
    number = row['row']
    cells = row['cells']
    original = cells.get('B', {}).get('value', '')
    signature = normalize(original)
    valid = bool(SIGNATURE.fullmatch(signature))
    matching = pdf_by_signature.get(signature, [])
    log_records = log_by_signature.get(signature, [])
    issues = []
    codes = []
    if not valid:
        issues.append('Niepoprawna sygnatura ' + (signature or '(brak)') + '; wymaga poprawienia w XLSX' + (' i nazwie PDF' if matching else ''))
        codes.append('INVALID_SIGNATURE')
    if valid and not matching:
        issues.append('Brak pliku ' + signature.replace('/', '_') + '.pdf w ZIP i rozpakowanym folderze')
        codes.append('MISSING_PDF')
    if len(rows_by_signature[signature]) > 1:
        issues.append('Powtórzona sygnatura w wierszach ' + ', '.join(map(str, rows_by_signature[signature])))
        codes.append('DUPLICATE_XLSX_SIGNATURE')
    if len(matching) > 1:
        issues.append('Więcej niż jeden PDF dla tej sygnatury')
        codes.append('DUPLICATE_PDF_SIGNATURE')
    for pdf in matching:
        for issue in pdf['issues']:
            issues.append(pdf['name'] + ': ' + issue)
            if pdf['size'] == 0:
                codes.append('EMPTY_PDF')
            else:
                codes.append('PDF_INTEGRITY')
    dates = {}
    for col, label in [('I', 'Data dokumentu'), ('J', 'Data otrzymania')]:
        parsed = valid_date(cells.get(col), date1904)
        dates[col] = parsed.date().isoformat() if parsed else None
        if parsed is None or (col == 'I' and parsed < datetime(2010, 1, 1)):
            issue = label + ': brak, niepoprawna wartość lub data nieobsługiwana przez importer'
            issues.append(issue)
            codes.append('INVALID_DATE')
            date_issues.append({'row': number, 'cell': col + str(number), 'value': cells.get(col, {}).get('value'), 'issue': issue})
    for col in ['F', 'G', 'H', 'O', 'P', 'Q', 'R', 'S', 'U']:
        value = cells.get(col, {}).get('value', '')
        if value:
            try:
                Decimal(re.sub(r'\s+', '', value.lower().replace('zł', '')).replace(',', '.'))
            except InvalidOperation:
                issue = 'Niepoprawna kwota w komórce ' + col + str(number)
                issues.append(issue)
                codes.append('INVALID_COST')
                cost_issues.append({'row': number, 'cell': col + str(number), 'value': value})
    if not log_records:
        issues.append('Brak potwierdzenia importu w dostarczonym logu')
        codes.append('NO_LOG_OK')
    elif issues:
        issues.append('Log zawiera Import OK pomimo powyższej rozbieżności')
    message = ('BŁĄD: ' + '. '.join(issues) + '.') if issues else 'OK: PDF obecny i strukturalnie poprawny; kopia zgodna z ZIP; import potwierdzony w logu.'
    output_rows.append({'row': number, 'cell': 'B' + str(number), 'originalSignature': original,
                        'normalizedSignature': signature, 'signatureCellType': cells.get('B', {}).get('type'),
                        'signatureValid': valid, 'status': 'ERROR' if issues else 'OK', 'message': message,
                        'codes': sorted(set(codes)), 'matchingPdf': [p['name'] for p in matching],
                        'logPresent': bool(log_records), 'logEntries': log_records, 'dates': dates})

known_signatures = set(rows_by_signature)
zip_signatures = {p['normalizedSignature'] for p in pdfs}
nonempty_hashes = defaultdict(list)
for pdf in pdfs:
    if pdf['size'] and pdf['sha256']:
        nonempty_hashes[pdf['sha256']].append(pdf['name'])
issues = {
    'missingPdfRows': [r for r in output_rows if 'MISSING_PDF' in r['codes']],
    'invalidSignatureRows': [r for r in output_rows if not r['signatureValid']],
    'emptyPdfRows': [r for r in output_rows if 'EMPTY_PDF' in r['codes']],
    'invalidPdfNames': [p['name'] for p in pdfs if not p['signatureValid']],
    'pdfIntegrityProblems': [p for p in pdfs if p['issues']],
    'extraPdfWithoutXlsx': [p['name'] for p in pdfs if p['normalizedSignature'] not in known_signatures],
    'extraFolderFiles': sorted(set(folder_files) - set(archive_names)),
    'missingFolderFiles': sorted(set(archive_names) - set(folder_files)),
    'duplicateXlsxSignatures': {s: r for s, r in rows_by_signature.items() if len(r) > 1},
    'duplicateArchiveNames': {n: count for n, count in Counter(archive_names).items() if count > 1},
    'duplicatePdfSignatures': {s: [p['name'] for p in ps] for s, ps in pdf_by_signature.items() if len(ps) > 1},
    'duplicateNonemptyPdfContent': [names for names in nonempty_hashes.values() if len(names) > 1],
    'duplicateLogSuccess': {s: records for s, records in log_by_signature.items() if len(records) > 1},
    'validPdfWithoutLogSuccess': [p['name'] for p in pdfs if p['signatureValid'] and p['normalizedSignature'] not in log_by_signature],
    'logSuccessWithoutPdf': [x for x in log_ok if x['signature'] not in zip_signatures],
    'logSuccessWithoutXlsx': [x for x in log_ok if x['signature'] not in known_signatures],
    'nonPdfArchiveEntries': non_pdf_entries,
    'dateProblems': date_issues,
    'costProblems': cost_issues,
}
summary = {
    'physicalRows': max(r['row'] for r in output_rows), 'headerRows': 2, 'dataRows': len(rows),
    'validXlsxSignatures': sum(r['signatureValid'] for r in output_rows),
    'invalidXlsxSignatures': sum(not r['signatureValid'] for r in output_rows),
    'zipPdfFiles': len(pdfs), 'zipValidSignaturePdfFiles': sum(p['signatureValid'] for p in pdfs),
    'zipInvalidSignaturePdfFiles': sum(not p['signatureValid'] for p in pdfs),
    'pdfEmpty': sum(p['size'] == 0 for p in pdfs), 'pdfStructurallyReadable': sum(p['containerReadable'] for p in pdfs),
    'pdfCrcValid': sum(p['crcValid'] for p in pdfs), 'folderFiles': len(folder_files),
    'folderMatchesZip': sum(p['extractedEqualsZip'] for p in pdfs),
    'logImportOk': len(log_ok), 'missingPdfValidXlsxRows': len(issues['missingPdfRows']),
    'okRows': sum(r['status'] == 'OK' for r in output_rows), 'errorRows': sum(r['status'] == 'ERROR' for r in output_rows),
    'dateProblems': len(date_issues), 'costProblems': len(cost_issues),
}
result = {
    'generatedAtUtc': datetime.now(timezone.utc).isoformat(),
    'sources': {'workbook': str(WORKBOOK), 'archive': str(ARCHIVE), 'folder': str(FOLDER), 'log': str(LOG)},
    'initialWorkbookSha256': digest(workbook_bytes),
    'archiveSha256': digest(ARCHIVE.read_bytes()), 'logSha256': digest(LOG.read_bytes()),
    'scope': 'Kontrola kompletności XLSX/ZIP/folder/log, sygnatur, duplikatów, dat i kwot odczytywanych przez importer oraz CRC i struktury PDF. Bez oceny treści prawnej, zgodności treści skanu z nazwą ani bezpośredniej kontroli bazy danych.',
    'summary': summary, 'rows': output_rows, 'issues': issues, 'pdfs': pdfs, 'workbookLayout': workbook_layout,
}
OUTPUT.parent.mkdir(parents=True, exist_ok=True)
OUTPUT.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({'summary': summary, 'initialWorkbookSha256': result['initialWorkbookSha256'],
                  'output': str(OUTPUT), 'pdfIntegrityProblems': [{'name': p['name'], 'size': p['size'], 'issues': p['issues']} for p in issues['pdfIntegrityProblems']],
                  'extraDuplicatesCounts': {k: len(v) for k, v in issues.items() if k.startswith(('extra','duplicate'))}}, ensure_ascii=False, indent=2))
