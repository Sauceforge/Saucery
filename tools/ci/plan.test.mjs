import test from 'node:test';
import assert from 'node:assert/strict';
import { createPlan, isSharedChange, packages, runCiPlan } from './plan.mjs';

test('no relevant changes create an empty plan', () => {
  const plan = createPlan([]);
  assert.equal(plan.has_packages, false);
  assert.deepEqual(plan.packages.include, []);
  assert.deepEqual(plan.integration.include, []);
});

test('NuGet tool alone runs its unit tests without Sauce Labs integration', () => {
  const plan = createPlan(['saucery-nuget']);
  assert.equal(plan.has_library, false);
  assert.equal(plan.has_tool, true);
  assert.equal(plan.has_integration, false);
  assert.equal(plan.packages.include[0].package_id, 'Saucery.NuGet');
});

test('each frontend selects its standard and real-device tests', () => {
  for (const [project, framework, id] of [
    ['saucery-nunit', 'NUnit', 'Saucery'],
    ['saucery-xunit', 'XUnit', 'Saucery.XUnit'],
    ['saucery-xunit3', 'XUnit3', 'Saucery.XUnit.v3'],
    ['saucery-tunit', 'TUnit', 'Saucery.TUnit'],
  ]) {
    const plan = createPlan([project]);
    assert.equal(plan.packages.include[0].package_id, id);
    assert.equal(plan.template_filter, framework);
    assert.equal(plan.integration.include.length, 2);
    assert.ok(plan.integration.include.every(s => s.framework === framework));
    assert.ok(plan.integration.include.some(s => s.assembly.endsWith('.RealDevices')));
  }
});

test('a Core-only selection runs all eight integration suites', () => {
  const plan = createPlan(['saucery-core']);
  assert.equal(plan.integration.include.length, 8);
  assert.equal(plan.has_core, true);
  assert.equal(plan.template_filter, '');
  assert.equal(plan.packages.include[0].tag_prefix, 'core');
});

test('every manual package selection uses its correct NuGet ID and distinct tag prefix', () => {
  const expected = [
    ['saucery-core', 'Saucery.Core', 'core'],
    ['saucery-nunit', 'Saucery', 'nunit'],
    ['saucery-xunit', 'Saucery.XUnit', 'xunit'],
    ['saucery-xunit3', 'Saucery.XUnit.v3', 'xunit3'],
    ['saucery-tunit', 'Saucery.TUnit', 'tunit'],
    ['saucery-nuget', 'Saucery.NuGet', 'saucery-nuget'],
  ];
  assert.equal(packages.length, expected.length);
  assert.equal(new Set(packages.map(p => p.tag_prefix)).size, expected.length);
  for (const [project, packageId, tagPrefix] of expected) {
    const { include } = createPlan([project]).packages;
    assert.equal(include.length, 1);
    assert.equal(include[0].package_id, packageId);
    assert.equal(include[0].tag_prefix, tagPrefix);
  }
});

test('all packages produce only eight deduplicated integration jobs', () => {
  const plan = createPlan(packages.map(p => p.name));
  assert.equal(plan.packages.include.length, 6);
  assert.equal(plan.integration.include.length, 8);
  assert.equal(new Set(plan.integration.include.map(s => s.suite)).size, 8);
  assert.equal(plan.has_library, true);
  assert.equal(plan.has_tool, true);
});

test('shared build/config/action changes require all packages', () => {
  for (const file of [
    'Directory.Packages.props', 'Saucery.slnx', '.github/workflows/nx-pipeline.yml',
    '.github/actions/publish-saucery-package/action.yml', 'tools/ci/plan.mjs',
    'src/FrontEnd/Directory.Build.props',
  ]) assert.equal(isSharedChange(file), true, file);
  for (const file of [
    'README.md', 'src/badges/downloads.svg',
    'src/Tools/NuGet/Saucery.NuGet/Program.cs', 'src/Testing/NUnit/Merlin.NUnit/test.cs',
  ]) assert.equal(isSharedChange(file), false, file);
});

test('unknown project names are rejected', () => {
  assert.throws(() => createPlan(['unknown']), /Unknown package project/);
});

test('GitHub Actions toolkit receives all plan outputs and the job summary', async t => {
  for (const selected of [[], ['saucery-nuget'], ['saucery-core'], packages.map(p => p.name)]) {
    const outputs = new Map();
    let summary = '';
    let writes = 0;
    const core = {
      setOutput(key, value) { outputs.set(key, value); },
      info: t.mock.fn(),
      summary: {
        addRaw(value) { summary += value; return this; },
        async write() { writes++; },
      },
    };
    const expected = createPlan(selected);
    assert.deepEqual(await runCiPlan(core, selected), expected);
    assert.deepEqual(Object.fromEntries(outputs), Object.fromEntries(
      Object.entries(expected).map(([key, value]) => [
        key, typeof value === 'object' ? JSON.stringify(value) : String(value),
      ])
    ));
    assert.deepEqual(core.info.mock.calls.map(call => call.arguments), [
      [`Affected packages: ${selected.join(', ') || '(none)'}`],
      [JSON.stringify(expected, null, 2)],
    ]);
    assert.match(summary, /^## Nx CI plan/);
    assert.ok(summary.includes(`Packages: ${expected.packages.include.map(p => p.package_id).join(', ') || 'none'}`));
    assert.ok(summary.includes(`Integration suites: ${expected.integration.include.map(s => s.suite).join(', ') || 'none'}`));
    assert.equal(writes, 1);
  }
});

test('failure writing the GitHub summary propagates to the workflow', async t => {
  const summaryError = new Error('summary unavailable');
  const core = {
    setOutput: t.mock.fn(),
    info: t.mock.fn(),
    summary: {
      addRaw: t.mock.fn(function () { return this; }),
      write: t.mock.fn(() => Promise.reject(summaryError)),
    },
  };

  await assert.rejects(runCiPlan(core, []), error => error === summaryError);

  const expected = createPlan([]);
  assert.deepEqual(core.setOutput.mock.calls.map(call => call.arguments),
    Object.entries(expected).map(([key, value]) => [
      key, typeof value === 'object' ? JSON.stringify(value) : String(value),
    ]));
  assert.deepEqual(core.summary.addRaw.mock.calls.map(call => call.arguments), [
    ['## Nx CI plan\n\nPackages: none\n\nIntegration suites: none\n'],
  ]);
  assert.equal(core.summary.write.mock.callCount(), 1);
});
