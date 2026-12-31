import test from 'node:test';
import assert from 'node:assert/strict';
import { createPlan, isSharedChange, packages } from './plan.mjs';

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
  assert.equal(plan.packages.include[0].tag_prefix, '');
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
