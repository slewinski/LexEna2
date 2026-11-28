import fs from 'node:fs/promises';
import { FileBlob, SpreadsheetFile } from '@oai/artifact-tool';

const root = 'E:/LexEna2/Tmp/ImportArtifactAudit';
const source = 'E:/EOB/BEK-Błąd/Egzekucja bezskuteczna 01.xlsx';
const outputDir = 'E:/LexEna2/outputs/import-audit-20261113';
const workbook = await SpreadsheetFile.importXlsx(await FileBlob.load(source));
if (process.argv[2] !== 'edit') {
  console.log((await workbook.inspect({kind: 'sheet', include: 'id,name', maxChars: 2000})).ndjson);
  console.log((await workbook.inspect({kind: 'region', sheetId: 'Arkusz1', range: 'A1:U2', maxChars: 4000, tableMaxRows: 2, tableMaxCols: 21})).ndjson);
  const preview = await workbook.render({sheetName: 'Arkusz1', range: 'A1:J6', scale: 1, format: 'png'});
  await fs.writeFile(`${root}/before.png`, new Uint8Array(await preview.arrayBuffer()));
  process.exit(0);
}

const audit = JSON.parse(await fs.readFile(`${root}/audit.json`, 'utf8'));
if (audit.rows.length !== 100 || audit.rows.some((row, i) => row.row !== i + 3)) {
  throw new Error('Unexpected worksheet row mapping.');
}
const sheet = workbook.worksheets.getItem('Arkusz1');
if (sheet.getRange('Z1:Z102').values.flat().some(value => value !== null && value !== '')) {
  throw new Error('Column Z is no longer empty.');
}
await fs.copyFile(source, `${root}/original.xlsx.backup`);
sheet.getRange('Z1:Z102').format.font = {name: 'Calibri', size: 10};
sheet.getRange('Z1:Z102').format.columnWidth = 130;
sheet.getRange('Z1:Z2').format = {
  fill: '#BFBFBF',
  font: {name: 'Calibri', size: 10, bold: true},
  horizontalAlignment: 'center',
  verticalAlignment: 'center',
  wrapText: true,
  borders: {preset: 'all', style: 'thin', color: '#000000'},
};
sheet.getRange('Z1').values = [['Kontrola kompletności i spójności (13.11.2026)']];
sheet.getRange('Z2').values = [['ZIP i folder: Egzekucja bezskuteczna 01a. Log: LexEnaLog.txt z 11.11.2026.']];
sheet.getRange('Z2').format.font = {name: 'Calibri', size: 9, bold: false};

const messages = audit.rows.map(row => {
  if (row.codes.includes('MISSING_PDF')) {
    return `BŁĄD: Brak ${row.normalizedSignature.replace('/', '_')}.pdf w ZIP i folderze. Brak potwierdzenia w logu.`;
  }
  if (row.codes.includes('INVALID_SIGNATURE')) {
    return `BŁĄD: Niepoprawna sygnatura ${row.originalSignature} w XLSX i nazwie PDF. Brak potwierdzenia importu w logu.`;
  }
  if (row.codes.includes('EMPTY_PDF')) {
    return `BŁĄD: ${row.normalizedSignature.replace('/', '_')}.pdf ma 0 bajtów w ZIP i folderze, mimo Import OK w logu.`;
  }
  if (row.status === 'OK') return 'OK: PDF czytelny i zgodny z ZIP. Log potwierdza zapis do LexEny i Wieny.';
  return row.message;
});
sheet.getRange('Z3:Z102').values = messages.map(value => [value]);
sheet.getRange('Z3:Z102').setNumberFormat('@');
sheet.getRange('Z3:Z102').format.horizontalAlignment = 'left';
sheet.getRange('Z3:Z102').format.verticalAlignment = 'center';
sheet.getRange('Z3:Z102').format.wrapText = false;
sheet.getRange('Z3:Z102').conditionalFormats.add('beginsWith', {
  text: 'BŁĄD:', format: {fill: '#FCE8E6', font: {color: '#9C0006'}},
});
workbook.recalculate();
console.log((await workbook.inspect({kind: 'region', sheetId: 'Arkusz1', range: 'Z25:Z28', maxChars: 1800, tableMaxRows: 4, tableMaxCols: 1})).ndjson);
console.log((await workbook.inspect({kind: 'region', sheetId: 'Arkusz1', range: 'Z85:Z88', maxChars: 1800, tableMaxRows: 4, tableMaxCols: 1})).ndjson);
console.log((await workbook.inspect({kind: 'match', searchTerm: '#REF!|#DIV/0!|#VALUE!|#NAME\\?|#N/A|#NUM!|#NULL!', options: {useRegex: true, maxResults: 20}, maxChars: 1200})).ndjson);
await fs.mkdir(outputDir, {recursive: true});
await (await SpreadsheetFile.exportXlsx(workbook)).save(`${outputDir}/Egzekucja bezskuteczna 01.xlsx`);
for (const [name, range] of [['after-header', 'Y1:Z8'], ['after-errors', 'Y25:Z28'], ['after-empty', 'Y85:Z88']]) {
  const preview = await workbook.render({sheetName: 'Arkusz1', range, scale: 1.3, format: 'png'});
  await fs.writeFile(`${root}/${name}.png`, new Uint8Array(await preview.arrayBuffer()));
}
await fs.writeFile(`${root}/written-messages.json`, JSON.stringify(messages, null, 2), 'utf8');
const report = [
  'ROZBIEŻNOŚCI ARTEFAKTÓW IMPORTU',
  'Kontrola: 13.11.2026',
  'Arkusz: Egzekucja bezskuteczna 01.xlsx (Arkusz1)',
  'Archiwum i rozpakowany folder: Egzekucja bezskuteczna 01a',
  'Log: LexEnaLog.txt, iteracja 11.11.2026 20:19:34–20:19:40',
  '',
  '67 pozycji z rozbieżnościami: 62 brakujące PDF-y, 3 niepoprawne sygnatury, 2 puste PDF-y.',
  'Pozostałe 33 pozycje: plik PDF czytelny, kopia identyczna z ZIP, zapis potwierdzony w logu.',
  'Brak duplikatów i dodatkowych plików. Wszystkie 38 plików folderu zgodne z ZIP.',
  'Zakres: sygnatury, obecność i strukturalna czytelność PDF, integralność ZIP, zgodność z logiem.',
  'Treści prawnej PDF i aktualnego stanu baz danych nie porównywano.',
  '',
  ...audit.rows.filter(row => row.status !== 'OK').map(row => `Wiersz ${row.row}\t${row.originalSignature}\t${messages[row.row - 3]}`),
  '',
].join('\r\n');
await fs.writeFile(`${outputDir}/Wszystkie rozbieżności.txt`, '\ufeff' + report, 'utf8');
console.log(JSON.stringify({output: `${outputDir}/Egzekucja bezskuteczna 01.xlsx`, errors: audit.summary.errorRows, ok: audit.summary.okRows}));
