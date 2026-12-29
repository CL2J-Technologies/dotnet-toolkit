// What generate-doc-samples.mjs must write in the generated regions of the documentation sample tests,
// what it must refuse, and that the committed regions are the ones it writes.
// Run with: node --test .github/scripts/generate-doc-samples.test.mjs

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./generate-doc-samples.mjs', import.meta.url));
const root = fileURLToPath(new URL('../../', import.meta.url));

const integration = 'cl2j.Database/cl2j.Database.IntegrationTests/DocumentationSamplesTests.cs';
const unit = 'cl2j.Database/cl2j.Database.Tests/DocumentationSamplesTests.cs';

// A sample file: what is written by hand, then an empty generated region.
const host = (byHand = '') => `${byHand}//<generated pages>
//</generated pages>
`;

const fence = (name, code, { indent = '', language = 'cs', notRun } = {}) =>
  [`<!-- compiled: ${name}${notRun ? `, not run: ${notRun}` : ''} -->`, '```' + language, ...code, '```']
    .map(line => (line ? indent + line : line)).join('\n') + '\n';

// Runs the script at the root of a tree made for the case and returns what it wrote.
function generate(files, { args = [] } = {}) {
  const dir = mkdtempSync(join(tmpdir(), 'cl2j-samples-'));
  try {
    const all = { [integration]: host(), [unit]: host(), ...files };
    for (const [path, content] of Object.entries(all)) {
      mkdirSync(dirname(join(dir, path)), { recursive: true });
      writeFileSync(join(dir, path), content);
    }
    const result = spawnSync(process.execPath, [script, ...args], { cwd: dir, encoding: 'utf8' });
    const read = path => readFileSync(join(dir, path), 'utf8');
    return { ...result, integration: read(integration), unit: read(unit), before: all };
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

// The namespace of a page in a region, without the usings every page of the region has.
function namespace(text, name) {
  const start = text.indexOf(`.Pages.${name}\n`);
  assert.notEqual(start, -1, `no namespace for ${name} in\n${text}`);
  const end = text.indexOf('\n}\n', start);
  return text.slice(start, end).split('\n').slice(2).filter(line => !/^    using /.test(line)).join('\n');
}

function ran(result) {
  assert.equal(result.status, 0, result.stderr);
  return result;
}

function refused(result, message) {
  assert.equal(result.status, 1, `expected a refusal, got ${result.status}: ${result.stderr}`);
  assert.match(result.stderr, message);
  assert.equal(result.integration, result.before[integration], 'a refusal writes nothing');
  assert.equal(result.unit, result.before[unit], 'a refusal writes nothing');
}

test('a type sample is declared in the namespace of its page, a statement sample is a method', () => {
  const result = ran(generate({
    'cl2j.Database/docs/keys.md': fence('Keys1', ['public class Row', '{', '}'])
      + fence('Keys2', ['var rows = database.Table<Row>();', '', 'await rows.CreateTable();']),
  }));

  assert.equal(namespace(result.integration, 'Keys'), [
    '',
    '    //sample: Keys1',
    '    public class Row',
    '    {',
    '    }',
    '    //end sample',
    '',
    '    public static class Samples',
    '    {',
    '        public static async Task Keys2(IDatabase database)',
    '        {',
    '            //sample: Keys2',
    '            var rows = database.Table<Row>();',
    '            ',
    '            await rows.CreateTable();',
    '            //end sample',
    '        }',
    '',
    '    }',
  ].join('\n'));
});

test('a page with types only has an empty Samples class', () => {
  const result = ran(generate({ 'cl2j.Database/docs/type-mapping.md': fence('TypeMapping1', ['[Table("A")]', 'public class A;']) }));

  assert.match(namespace(result.integration, 'TypeMapping'), /public static class Samples\n    \{\n    \}$/);
});

test('a declaration after comments and using lines is a type, and the using lines are left out', () => {
  const result = ran(generate({
    'cl2j.Database/docs/keys.md': fence('Keys1', ['using System.Text;', '', '/// <summary>Keys.</summary>', 'internal sealed record Key(int Id);']),
  }));

  assert.match(namespace(result.integration, 'Keys'), /\/\/sample: Keys1\n    \/\/\/ <summary>Keys\.<\/summary>\n    internal sealed record Key\(int Id\);\n    \/\/end sample/);
});

test('the parameters of a method are what the sample uses and does not declare, in a fixed order', () => {
  const signature = code => {
    const result = ran(generate({ 'cl2j.Database/docs/keys.md': fence('K', code) }));
    return /public static async Task K\((.*)\)/.exec(result.integration)[1];
  };

  assert.equal(signature(['await database.Table<Row>().QueryKey(id);', 'Console.WriteLine(order.Id);']),
    'IDatabase database, Order order, string id');
  assert.equal(signature(['var customer = new Customer();', 'await database.Sql($"SELECT {customer}").Execute(cancellationToken);']),
    'IDatabase database, CancellationToken cancellationToken');
  assert.equal(signature(['services.AddSqlServerDatabase(o => o.ConnectionString = "Server=a;Database=b");']),
    'IServiceCollection services');
  assert.equal(signature(['services.AddSqlServerDatabase((provider, o) => o.ConnectionString = provider.Name);']),
    'IServiceCollection services, string connectionString');
  assert.equal(signature(['var services = new ServiceCollection();', 'services.Add(connectionString);']),
    'string connectionString');
  assert.equal(signature(['// database, order and id are only words here', 'var x = new { database = 1 }.database + "id";',
    'Console.WriteLine($"{x} order");']), '');
  assert.equal(signature(['foreach (var customer in rows) Use(customer);', 'rows.Where(order => order.Id > 0);',
    'string id = "a";', 'Order? other = null;', 'Use(id, other);']), '');
});

test('a sample that names another provider, or is on the page of one, goes to the unit tests', () => {
  const result = ran(generate({
    'cl2j.Database/docs/getting-started.md': fence('GettingStarted1', ['services.AddSqlServerDatabase(o => o.ConnectionString = connectionString);'])
      + fence('GettingStarted2', ['services.AddPostgreSqlDatabase(o => o.ConnectionString = connectionString);']),
    'cl2j.Database/docs/providers/mysql.md': fence('ProvidersMysql1', ['public class Binary;']),
    'cl2j.Database/cl2j.Database.MySql/README.md': fence('ReadmeMySql1', ['services.Add();']),
  }));

  assert.match(result.integration, /Task GettingStarted1\(/);
  assert.doesNotMatch(result.integration, /GettingStarted2|ProvidersMysql1|ReadmeMySql1/);
  assert.match(result.unit, /Task GettingStarted2\(/);
  assert.match(result.unit, /\.Pages\.ProvidersMysql\n/);
  assert.match(result.unit, /\.Pages\.ReadmeMySql\n/);
  assert.match(result.unit, /using cl2j\.Database\.MySql;/);
  assert.doesNotMatch(result.integration, /using cl2j\.Database\.MySql;/);
});

test('pages are in order: the README, the pages of docs, the package READMEs, without the migration guide', () => {
  const sample = name => fence(name, [`public class ${name};`]);
  const result = ran(generate({
    'cl2j.Database/cl2j.Database.SqlServer/README.md': sample('D'),
    'cl2j.Database/docs/type-mapping.md': sample('C'),
    'cl2j.Database/docs/bulk-insert.md': sample('B'),
    'cl2j.Database/docs/migrating-to-7.md': sample('Guide'),
    'cl2j.Database/README.md': sample('A'),
  }));

  assert.deepEqual([...result.integration.matchAll(/\.Pages\.(\w+)/g)].map(m => m[1]),
    ['Readme', 'BulkInsert', 'TypeMapping', 'ReadmeSqlServer']);
});

test('a sample written by hand is not generated, and a page of hand-written samples has no namespace', () => {
  const result = ran(generate({
    'cl2j.Database/docs/bulk-insert.md': fence('BulkInsert1', ['await database.Run();']),
    'cl2j.Database/cl2j.Database.PostgreSql.IntegrationTests/DocumentationSamplesTests.cs': '    //sample: BulkInsert1\n    //end sample\n',
  }));

  assert.doesNotMatch(result.integration, /BulkInsert/);
});

test('an indented fence keeps its indentation, and a second run changes nothing', () => {
  const page = { 'cl2j.Database/docs/keys.md': fence('K', ['await database.A()', '    .B();'], { indent: '  ', language: 'csharp', notRun: 'why' }) };
  const first = ran(generate(page));
  const second = ran(generate({ ...page, [integration]: first.integration, [unit]: first.unit }));

  assert.match(first.integration, /\n              await database\.A\(\)\n                  \.B\(\);\n/);
  assert.equal(second.integration, first.integration);
  assert.equal(second.unit, first.unit);
});

test('the line endings of the file and what is outside the region are kept', () => {
  const byHand = 'class Before;\r\n';
  const result = ran(generate({
    'cl2j.Database/docs/keys.md': '<!-- compiled: K -->\r\n```cs\r\npublic class K;\r\n```\r\n',
    [integration]: `${byHand}//<generated pages>\r\nold\r\n//</generated pages>\r\nclass After;\r\n`,
  }));

  assert.ok(result.integration.startsWith(byHand + '//<generated pages>\r\n#pragma'));
  assert.ok(result.integration.endsWith('//</generated pages>\r\nclass After;\r\n'));
  assert.doesNotMatch(result.integration, /[^\r]\n|\nold/);
});

test('a fence with no marker is refused, with its page and line', () => {
  refused(generate({ 'cl2j.Database/docs/keys.md': 'text\n\n```cs\nvar a = 1;\n```\n' }), /docs\/keys\.md:3: .*no marker/);
});

test('a fence left open is refused', () => {
  refused(generate({ 'cl2j.Database/docs/keys.md': '<!-- compiled: K -->\n```cs\nvar a = 1;\n' }), /docs\/keys\.md:2: .*not closed/);
});

test('a name two fences have is refused', () => {
  refused(generate({ 'cl2j.Database/docs/keys.md': fence('K', ['a();']) + fence('K', ['b();']) }), /two fences are named K/);
});

test('a file without the two region markers is refused', () => {
  refused(generate({ 'cl2j.Database/docs/keys.md': fence('K', ['a();']), [unit]: '//<generated pages>\n' }),
    /cl2j\.Database\.Tests\/DocumentationSamplesTests\.cs: .*<generated pages>/);
});

test('a run outside the root of the repository is refused', () => {
  const result = spawnSync(process.execPath, [script], { cwd: tmpdir(), encoding: 'utf8' });

  assert.equal(result.status, 1);
  assert.match(result.stderr, /root of the repository/);
});

const statements = 'cl2j.Database/documentation-statements.txt';

// The lines of a method of the integration region, without their indentation.
const method = (text, name) => text.slice(text.indexOf('//sample: ' + name + '\n'), text.indexOf('//end sample', text.indexOf('//sample: ' + name + '\n')))
  .split('\n').slice(1, -1).map(line => line.trim());

const page = code => ({ 'cl2j.Database/docs/keys.md': fence('K', code) });

test('a stated result is checked after the statement its comment is on', () => {
  const result = ran(generate({
    ...page(['var row = new Row(); // the row', 'await rows.Insert(row); // row.Id is 1', 'Done();']),
    [statements]: '# why\n[K] row.Id is 1\nAssert.Equal(1, row.Id);\nAssert.NotNull(row);\n',
  }));

  assert.deepEqual(method(result.integration, 'K'), [
    'var row = new Row(); // the row', 'await rows.Insert(row); // row.Id is 1',
    'Assert.Equal(1, row.Id); //stated', 'Assert.NotNull(row); //stated', 'Done();',
  ]);
});

test('a comment on a line of its own is checked after the statement below it, and a closing brace ends one', () => {
  const result = ran(generate({
    ...page(['// added once', 'var added = await rows', '    .Add();', 'using (a)', '{', '} // released', 'Done();']),
    [statements]: '[K] added once\nAssert.True(added);\n\n[K] released\nAssert.True(free);\n',
  }));

  assert.deepEqual(method(result.integration, 'K'), [
    '// added once', 'var added = await rows', '.Add();', 'Assert.True(added); //stated',
    'using (a)', '{', '} // released', 'Assert.True(free); //stated', 'Done();',
  ]);
});

test('a statement of a type sample is checked in another sample, after the line it names', () => {
  const result = ran(generate({
    'cl2j.Database/docs/keys.md': fence('T', ['public class Row', '{', '    public int Id; // int NOT NULL', '}'])
      + fence('K', ['await rows.CreateTable(); // made', 'Done();']),
    [statements]: '[T] int NOT NULL\nin: K\nafter: await rows.CreateTable();\nAssert.Column();\n',
  }));

  assert.deepEqual(method(result.integration, 'K'),
    ['await rows.CreateTable(); // made', 'Assert.Column(); //stated', 'Done();']);
});

test('a name in braces takes its value from the comment, so a page that changes it changes the check', () => {
  const check = comment => method(ran(generate({
    ...page(['await rows.Insert(row); // ' + comment]),
    [statements]: '[K] row.Id is {first}, then {next}\nAssert.Equal({first}, row.Id);\nAssert.Equal("{next} {\\"other\\"}", text);\n',
  })).integration, 'K').slice(1);

  assert.deepEqual(check('row.Id is 1001, then 1002'),
    ['Assert.Equal(1001, row.Id); //stated', 'Assert.Equal("1002 {\\"other\\"}", text); //stated']);
  assert.match(check('row.Id is 7, then 8')[0], /Equal\(7, row\.Id\)/);
});

test('a checked region is the same on a second run', () => {
  const files = { ...page(['a(); // one']), [statements]: '[K] one\nAssert.One();\n' };
  const first = ran(generate(files));
  const second = ran(generate({ ...files, [integration]: first.integration, [unit]: first.unit }));

  assert.equal(second.integration, first.integration);
});

test('a statement that no longer matches its page is refused', () => {
  const cases = [
    ['[Gone] one\nx();\n', /no sample is named Gone/],
    ['[K] two\nx();\n', /\[K\] two: the sample K has no such comment/],
    ['[K] {any}\nx();\n', /\[K\] \{any\}: 3 comments of the sample K match/],
    ['[K] one\nin: Gone\nafter: a();\nx();\n', /no sample is named Gone/],
    ['[K] one\nin: K\nafter: z();\nx();\n', /the sample K has no line z\(\);/],
    ['[K] one\nin: K\nx();\n', /\[K\] one: in: needs after:/],
    ['[K] open\nx();\n', /\[K\] open: no statement ends after this comment/],
    ['[K] one\n', /\[K\] one: there is nothing to check/],
    ['x();\n', /documentation-statements\.txt:1: .*\[Sample\] comment/],
  ];
  for (const [content, message] of cases)
    refused(generate({ ...page(['a(); // one', 'b(); // other', 'c( // open']), [statements]: content }), message);
});

test('a statement of a sample written by hand is refused: the sample makes its own checks', () => {
  refused(generate({
    ...page(['a(); // one']),
    'cl2j.Database/cl2j.Database.Tests/DocumentationSamplesTests.cs': '//sample: K\n//end sample\n//<generated pages>\n//</generated pages>\n',
    [statements]: '[K] one\nx();\n',
  }), /the sample K is written by hand/);
});

test('the committed regions are the ones the script writes', () => {
  const dir = mkdtempSync(join(tmpdir(), 'cl2j-samples-'));
  try {
    cpSync(join(root, 'cl2j.Database'), join(dir, 'cl2j.Database'), {
      recursive: true,
      filter: path => !/[\\/](bin|obj)$/.test(path),
    });
    const result = spawnSync(process.execPath, [script], { cwd: dir, encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);

    for (const path of [integration, unit])
      assert.equal(readFileSync(join(dir, path), 'utf8'), readFileSync(join(root, path), 'utf8'),
        `${path} is not what the script writes: run node .github/scripts/generate-doc-samples.mjs`);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});
