// Writes the `//<generated pages>` regions of the documentation sample tests from the C# fences of the
// Database pages. A fence is preceded by `<!-- compiled: Name -->`; the sample of that name is either
// written by hand in one of the DocumentationSamplesTests.cs files, or generated here.
// A result a comment states, and that the sample does not print, is checked by the lines the statements
// file gives for it: they are written into the generated sample, each ending with //stated.
// Run at the root of the repository: node .github/scripts/generate-doc-samples.mjs

import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';

const database = 'cl2j.Database';
// The migration guide shows 6.x code too: all its samples are written by hand.
const guide = 'docs/migrating-to-7.md';
const statementsFile = `${database}/documentation-statements.txt`;
const stated = ' //stated';
const packages = ['MySql', 'PostgreSql', 'SqlServer', 'SqlServer.Maintenance'];
const otherProviderPages = [
  'docs/providers/implementing-a-provider.md', 'docs/providers/mysql.md', 'docs/providers/postgresql.md',
  'cl2j.Database.MySql/README.md', 'cl2j.Database.PostgreSql/README.md',
];

const usings = [
  'System.Data', 'System.Data.Common', 'System.Text.Json', 'Microsoft.Extensions.Configuration',
  'Microsoft.Extensions.DependencyInjection', 'Microsoft.Extensions.Logging', 'Microsoft.Extensions.Options',
  'cl2j.Database.CommandBuilders', 'cl2j.Database.Configuration', 'cl2j.Database.DataAnnotations',
  'cl2j.Database.Databases', 'cl2j.Database.Descriptors', 'cl2j.Database.Exceptions', 'cl2j.Database.Helpers',
  'cl2j.Database.Keys', 'cl2j.Database.SqlServer', 'cl2j.Database.TypeHandlers',
];
// Only the unit tests reference the other providers.
const otherProviderUsings = ['cl2j.Database.MySql', 'cl2j.Database.PostgreSql'];

const regions = {
  integration: { project: 'cl2j.Database.IntegrationTests', usings },
  unit: { project: 'cl2j.Database.Tests', usings: usings.toSpliced(usings.indexOf('cl2j.Database.SqlServer'), 0, ...otherProviderUsings) },
};

const begin = '//<generated pages>';
const end = '//</generated pages>';
const pragma = '#pragma warning disable CS1998, CS0219, CS0168, IDE0059, IDE0051, CA1822, CA1812, CA1852, CS8321, CS0162, CA1861, CA2007, xUnit1051, CS0618';

// What a sample may use without declaring it, in the order of the parameters of its method.
const parameters = [
  ['database', 'IDatabase'], ['services', 'IServiceCollection'], ['connectionString', 'string'],
  ['customer', 'Customer'], ['order', 'Order'], ['id', 'string'], ['cancellationToken', 'CancellationToken'],
];

class Refused extends Error {}

const read = path => readFileSync(path, 'utf8');
const lines = text => text.split(/\r?\n/);

function pages() {
  const docs = existsSync(`${database}/docs`)
    ? readdirSync(`${database}/docs`, { recursive: true }).map(file => `docs/${file.replaceAll('\\', '/')}`)
    : [];
  return ['README.md', ...docs.filter(file => file.endsWith('.md') && file !== guide).sort(),
    ...packages.map(name => `cl2j.Database.${name}/README.md`)].filter(page => existsSync(`${database}/${page}`));
}

// The namespace of the samples of a page: README.md is Readme, docs/providers/mysql.md is ProvidersMysql,
// cl2j.Database.MySql/README.md is ReadmeMySql.
function pageName(page) {
  const readme = /^cl2j\.Database\.(.+)\/README\.md$/.exec(page);
  if (readme)
    return `Readme${readme[1].replaceAll('.', '')}`;
  if (page === 'README.md')
    return 'Readme';
  return page.slice('docs/'.length, -'.md'.length).split(/[/.-]/).map(part => part[0].toUpperCase() + part.slice(1)).join('');
}

// The C# fences of a page: the name of their marker and their lines, as the page indents them, without
// the using directives, which are for the reader.
function fences(page) {
  const text = lines(read(`${database}/${page}`));
  const found = [];
  for (let i = 0; i < text.length; i++) {
    if (!/^```(cs|csharp)$/.test(text[i].trim()))
      continue;

    let before = i - 1;
    while (before >= 0 && !text[before].trim())
      before--;
    const marker = /^<!-- compiled: (\w+)(?:, not run: .+)? -->$/.exec(text[before]?.trim() ?? '');
    if (!marker)
      throw new Refused(`${database}/${page}:${i + 1}: a C# fence with no marker, such as <!-- compiled: Name -->.`);

    const close = text.findIndex((line, at) => at > i && line.trim() === '```');
    if (close < 0)
      throw new Refused(`${database}/${page}:${i + 1}: the fence is not closed.`);
    const code = text.slice(i + 1, close).filter(line => !/^using\s+[\w.]+;$/.test(line.trim()));
    while (code.length && !code[0].trim())
      code.shift();
    while (code.length && !code.at(-1).trim())
      code.pop();

    found.push({ page, name: marker[1], code });
    i = close;
  }
  return found;
}

// The names of the samples written by hand: those outside the generated regions.
function writtenByHand() {
  const names = new Set();
  for (const project of readdirSync(database)) {
    const file = `${database}/${project}/DocumentationSamplesTests.cs`;
    if (!existsSync(file))
      continue;
    let generated = false;
    for (const line of lines(read(file)).map(line => line.trim())) {
      if (line === begin || line === end)
        generated = line === begin;
      else if (!generated && line.startsWith('//sample: '))
        names.add(line.slice('//sample: '.length));
    }
  }
  return names;
}

// A line without its comment and without the text of its strings, the holes of an interpolated string
// being code; and that comment, when the line has one.
function split(line) {
  let code = '';
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (c === '/' && line[i + 1] === '/')
      return { code, comment: line.slice(i + 2).trim(), at: i };
    if (c !== '"' && c !== "'") {
      code += c;
      continue;
    }

    const interpolated = line[i - 1] === '$';
    let depth = 0;
    code += c;
    for (i++; i < line.length && (depth > 0 || line[i] !== c); i++) {
      if (line[i] === '\\')
        i++;
      else if (interpolated && line[i] === '{' && line[i + 1] === '{')
        i++;
      else if (interpolated && line[i] === '{') {
        depth++;
        code += ' ';
      } else if (depth > 0 && line[i] === '}') {
        depth--;
        code += ' ';
      } else if (depth > 0)
        code += line[i];
    }
    code += c;
  }
  return { code, comment: null, at: line.length };
}

const codeOf = sample => sample.code.map(line => split(line).code).join('\n');

const declaresType = sample =>
  /^\s*(\[|((public|internal|file|sealed|abstract|static|partial|readonly)\s+)*(class|record|struct|enum|interface)\b)/.test(
    sample.code.map(line => split(line).code).find(line => line.trim()) ?? '');

function parametersOf(sample) {
  const code = codeOf(sample);
  const needs = name => {
    const used = new RegExp(`(?<![\\w.])${name}\\b(?!\\s*(:|=(?![=>])))`).test(code);
    const declared = new RegExp(
      `\\b(var|string|int|Guid|[A-Z]\\w*(<[^;=()]*>)?\\??)\\s+${name}\\b\\s*(=(?![=>])|in\\b|;)`
      + `|(?<![\\w.])${name}\\s*=>|\\([^()]*(?<![\\w.])${name}\\b[^()]*\\)\\s*=>`).test(code);
    return used && !declared;
  };
  // A sample that registers a database is given a connection string, unless it writes its own.
  const registers = needs('services') && !sample.code.some(line => /"(Server|Host)=/.test(line));
  return parameters.filter(([name]) => needs(name) || (name === 'connectionString' && registers))
    .map(([name, type]) => `${type} ${name}`).join(', ');
}

const namesAnotherProvider = sample => otherProviderPages.includes(sample.page) || /MySql|PostgreSql/.test(codeOf(sample));

const marked = (sample, indent) =>
  [`//sample: ${sample.name}`, ...sample.code, '//end sample'].map(line => indent + line);

// The entries of the statements file: a header [Sample] and the comment as the page writes it after //,
// then optionally in: and after:, then the C# that checks it, up to a blank line.
function statements() {
  if (!existsSync(statementsFile))
    return [];

  const found = [];
  let entry = null;
  lines(read(statementsFile)).forEach((line, index) => {
    const text = line.trim();
    const header = /^\[(\w+)\] (.+)$/.exec(line);
    if (!text)
      entry = null;
    else if (text.startsWith('#'))
      return;
    else if (header)
      found.push(entry = { name: header[1], comment: header[2].trim(), where: null, after: null, code: [] });
    else if (!entry)
      throw new Refused(`${statementsFile}:${index + 1}: a header such as [Sample] comment is expected.`);
    else if (!entry.code.length && text.startsWith('in: '))
      entry.where = text.slice('in: '.length);
    else if (!entry.code.length && text.startsWith('after: '))
      entry.after = text.slice('after: '.length);
    else
      entry.code.push(line);
  });
  return found;
}

// The one line of a sample whose comment is the one of an entry, and the values of its {names}.
function commented(sample, { comment }) {
  const pattern = comment.replace(/[.*+?^$()|[\]\\]/g, '\\$&').replace(/[{}]/g, '\\$&').replace(/\\\{([a-z]+)\\\}/g, '(?<$1>.+?)');
  const matches = sample.code
    .map((line, at) => ({ at, match: new RegExp(`^${pattern}$`).exec(split(line).comment ?? '') }))
    .filter(found => found.match);
  if (matches.length !== 1) {
    const problem = matches.length ? `${matches.length} comments of the sample ${sample.name} match` : `the sample ${sample.name} has no such comment`;
    throw new Refused(`${statementsFile}: [${sample.name}] ${comment}: ${problem}.`);
  }
  return { at: matches[0].at, values: matches[0].match.groups ?? {} };
}

const bare = line => line.slice(0, split(line).at).trim();

// Writes the check of each entry into the sample it goes to, below the line it names, or else below the
// statement its comment is on or above.
function check(samples, hand) {
  const byName = new Map(samples.map(sample => [sample.name, sample]));
  const named = name => {
    if (hand.has(name))
      throw new Refused(`${statementsFile}: the sample ${name} is written by hand: it makes its own checks.`);
    if (!byName.has(name))
      throw new Refused(`${statementsFile}: no sample is named ${name}.`);
    return byName.get(name);
  };

  const inserts = new Map();
  for (const entry of statements()) {
    const refuse = problem => new Refused(`${statementsFile}: [${entry.name}] ${entry.comment}: ${problem}.`);
    const source = named(entry.name);
    const { at, values } = commented(source, entry);
    if (!entry.code.length)
      throw refuse('there is nothing to check');
    if (entry.where && !entry.after)
      throw refuse('in: needs after:');

    const target = entry.where ? named(entry.where) : source;
    const below = entry.after
      ? target.code.findIndex(line => bare(line) === entry.after)
      : target.code.findIndex((line, i) => i >= at && /[;}]$/.test(bare(line)));
    if (below < 0)
      throw entry.after ? refuse(`the sample ${target.name} has no line ${entry.after}`) : refuse('no statement ends after this comment');

    const indent = /^\s*/.exec(target.code[below])[0];
    const code = entry.code.map(line => indent + line.replace(/\{([a-z]+)\}/g, (all, name) => values[name] ?? all) + stated);
    const mine = inserts.get(target) ?? new Map();
    inserts.set(target, mine.set(below, [...(mine.get(below) ?? []), ...code]));
  }

  for (const [sample, mine] of inserts)
    sample.code = sample.code.flatMap((line, i) => [line, ...(mine.get(i) ?? [])]);
}

function namespace(region, page, samples) {
  const types = samples.filter(sample => sample.type);
  const methods = samples.filter(sample => !sample.type);
  return [
    `namespace ${region.project}.DocumentationSamples.Pages.${pageName(page)}`,
    '{',
    ...region.usings.map(name => `    using ${name};`),
    '',
    ...types.flatMap(sample => [...marked(sample, '    '), '']),
    '    public static class Samples',
    '    {',
    ...methods.flatMap(sample => [
      `        public static async Task ${sample.name}(${sample.parameters})`,
      '        {',
      ...marked(sample, '            '),
      '        }',
      '',
    ]),
    '    }',
    '}',
  ].join('\n');
}

// The file with its region rewritten, in its own line endings.
function rewrite(path, blocks) {
  const text = read(path);
  const newline = text.includes('\r\n') ? '\r\n' : '\n';
  const file = lines(text);
  const from = file.findIndex(line => line.trim() === begin);
  const to = file.findIndex(line => line.trim() === end);
  if (from < 0 || to < from)
    throw new Refused(`${path}: the lines ${begin} and ${end} are needed.`);
  const region = blocks.length ? [pragma, ...blocks.join('\n\n').split('\n'), ''] : [];
  return { path, text, written: file.toSpliced(from + 1, to - from - 1, ...region).join(newline) };
}

function main() {
  if (!existsSync(database))
    throw new Refused(`No ${database} folder: run this script at the root of the repository.`);

  const samples = pages().flatMap(fences);
  const names = new Set();
  for (const { name, page } of samples) {
    if (names.has(name))
      throw new Refused(`${database}/${page}: two fences are named ${name}.`);
    names.add(name);
  }

  const hand = writtenByHand();
  const generated = samples.filter(sample => !hand.has(sample.name));
  // What a sample uses, and where it goes, is what the page shows: decided before its checks are added.
  for (const sample of generated) {
    sample.parameters = parametersOf(sample);
    sample.otherProvider = namesAnotherProvider(sample);
    sample.type = declaresType(sample);
  }
  check(generated, hand);
  const files = Object.entries(regions).map(([key, region]) => {
    const mine = generated.filter(sample => sample.otherProvider === (key === 'unit'));
    // A page keeps its namespace when all it has here are types.
    const blocks = [...new Set(mine.map(sample => sample.page))]
      .map(page => namespace(region, page, mine.filter(sample => sample.page === page)));
    return rewrite(`${database}/${region.project}/DocumentationSamplesTests.cs`, blocks);
  });

  for (const { path, text, written } of files) {
    if (written !== text) {
      writeFileSync(path, written);
      console.log(`Written: ${path}`);
    }
  }
}

try {
  main();
} catch (error) {
  if (!(error instanceof Refused))
    throw error;
  console.error(error.message);
  process.exitCode = 1;
}
