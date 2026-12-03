import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../src/scripts/feature-navigation.js', import.meta.url), 'utf8');

function setup({ supported = true, navigation = true } = {}) {
  const sections = ['search', 'inspector', 'editing'].map((id) => ({ id }));
  const links = sections.map((section) => ({
    attributes: new Map(),
    getAttribute: () => '#' + section.id,
    setAttribute(name, value) { this.attributes.set(name, value); },
    removeAttribute(name) { this.attributes.delete(name); },
  }));
  const observed = [];
  let callback;
  const window = supported ? { IntersectionObserver: class {
    constructor(listener) { callback = listener; }
    observe(section) { observed.push(section); }
  } } : {};
  const document = { querySelector: (selector) => selector === '.feature-nav'
    ? (navigation ? { querySelectorAll: () => links } : null)
    : sections.find((section) => '#' + section.id === selector) };
  runInNewContext(source, { document, window });
  return { sections, links, observed, update: (entries) => callback(entries) };
}

test('feature navigation observes all linked sections without changing their links', () => {
  const page = setup();
  assert.deepEqual(page.observed, page.sections);
  assert.equal(page.links[0].getAttribute('href'), '#search');
  assert.equal(page.links[0].attributes.has('aria-current'), false);
});

test('active navigation follows reading order when adjacent sections overlap', () => {
  const page = setup();
  page.update([
    { target: page.sections[1], isIntersecting: true },
    { target: page.sections[0], isIntersecting: true },
  ]);
  assert.equal(page.links[0].attributes.get('aria-current'), 'location');
  assert.equal(page.links[1].attributes.has('aria-current'), false);
  page.update([{ target: page.sections[0], isIntersecting: false }]);
  assert.equal(page.links[0].attributes.has('aria-current'), false);
  assert.equal(page.links[1].attributes.get('aria-current'), 'location');
});

test('leaving the feature area clears the current-location marker', () => {
  const page = setup();
  page.update([{ target: page.sections[2], isIntersecting: true }]);
  page.update([{ target: page.sections[2], isIntersecting: false }]);
  assert.equal(page.links[2].attributes.has('aria-current'), false);
});

test('missing navigation or observer support preserves ordinary anchor behavior', () => {
  for (const options of [{ supported: false }, { navigation: false }]) {
    const page = setup(options);
    assert.equal(page.observed.length, 0);
    assert.equal(page.links[0].getAttribute('href'), '#search');
    assert.equal(page.links[0].attributes.has('aria-current'), false);
  }
});
