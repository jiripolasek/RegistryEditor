import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../src/scripts/lightbox.js', import.meta.url), 'utf8');

function element(properties = {}) {
  const events = {};
  const attributes = new Map();
  return {
    ...properties, attributes,
    addEventListener: (type, listener) => { events[type] = listener; },
    setAttribute: (name, value) => attributes.set(name, value),
    removeAttribute: (name) => attributes.delete(name),
    hasAttribute: (name) => attributes.has(name),
    toggleAttribute(name, enabled) { enabled ? attributes.set(name, '') : attributes.delete(name); },
    emit(type, properties = {}) {
      const event = { button: 0, target: this, currentTarget: this, preventDefault() { this.prevented = true; }, ...properties };
      events[type]?.(event);
      return event;
    },
    click() { if (!this.disabled) this.emit('click'); },
  };
}

function setup({ supported = true, width = 1460, height = 928, padding = '0px', backgroundColor = 'transparent' } = {}) {
  const image = element({ naturalWidth: width, naturalHeight: height, style: {} });
  const viewport = { clientWidth: 1000, clientHeight: 600, scrollLeft: 0, scrollTop: 0 };
  const caption = {};
  const original = {};
  const zoom = element();
  const close = element();
  const link = element({
    href: 'https://example.test/original.png',
    querySelector: () => ({ alt: 'Demo screenshot', src: 'thumbnail.png', getAttribute: (name) => String(name === 'width' ? width : height) }),
    closest: () => ({ querySelector: () => ({ textContent: ' Current demo values. ' }) }),
    focus(options) { this.focused = options.preventScroll; },
  });
  const controls = { image, viewport, caption, original, zoom, close };
  const dialog = element({
    open: false, style: {},
    querySelector: (selector) => controls[selector.slice('[data-lightbox-'.length, -1)],
    showModal: supported ? function () { this.open = true; } : undefined,
    close() { this.open = false; this.emit('close'); },
  });
  const window = element({ getComputedStyle: () => ({ padding, backgroundColor }) });
  const document = { activeElement: null, querySelector: () => dialog, querySelectorAll: () => [link] };
  dialog.querySelectorAll = () => [...(zoom.disabled ? [] : [zoom]), original, close, viewport];
  for (const control of [zoom, original, close, viewport]) control.focus = () => { document.activeElement = control; };
  runInNewContext(source, { document, window });
  return { ...controls, link, dialog, window, document };
}

test('lightbox loads the original image, zooms, and restores opener focus on close', () => {
  const page = setup();
  assert.equal(page.link.emit('click').prevented, true);
  assert.equal(page.dialog.open, true);
  assert.equal(page.image.src, page.link.href);
  assert.equal(page.original.href, page.link.href);
  assert.equal(page.image.width, 1460);
  assert.equal(page.image.alt, 'Demo screenshot');
  assert.equal(page.caption.textContent, 'Current demo values.');
  assert.equal(page.link.attributes.get('aria-haspopup'), 'dialog');
  page.image.emit('load');
  assert.equal(page.zoom.disabled, false);
  page.zoom.click();
  assert.equal(page.dialog.hasAttribute('data-zoomed'), true);
  assert.equal(page.zoom.attributes.get('aria-pressed'), 'true');
  page.image.click();
  assert.equal(page.dialog.hasAttribute('data-zoomed'), false);
  page.viewport.scrollLeft = 100;
  page.close.click();
  assert.equal(page.dialog.open, false);
  assert.equal(page.viewport.scrollLeft, 0);
  assert.equal(page.link.focused, true);
});

test('modified and non-primary clicks retain normal image-link behavior', () => {
  for (const properties of [{ ctrlKey: true }, { metaKey: true }, { shiftKey: true }, { altKey: true }, { button: 1 }]) {
    const page = setup();
    assert.equal(page.link.emit('click', properties).prevented, undefined);
    assert.equal(page.dialog.open, false);
  }
});

test('backdrop closes only when the pointer gesture starts and ends outside the content', () => {
  const page = setup();
  page.link.click();
  page.dialog.emit('pointerdown', { target: page.image });
  page.dialog.emit('click');
  assert.equal(page.dialog.open, true);
  page.dialog.emit('pointerdown');
  page.dialog.emit('click');
  assert.equal(page.dialog.open, false);
});

test('images that already fit stay at native size and can zoom after the viewport shrinks', () => {
  const page = setup({ width: 340, height: 310 });
  page.link.click();
  page.image.emit('load');
  assert.equal(page.zoom.disabled, true);
  page.viewport.clientWidth = 300;
  page.window.emit('resize');
  assert.equal(page.zoom.disabled, false);
});

test('screenshot padding carries into the lightbox and counts toward native size', () => {
  const page = setup({ width: 980, height: 570, padding: '24px', backgroundColor: 'rgb(244, 244, 244)' });
  page.link.click();
  assert.equal(page.image.style.padding, '24px');
  assert.equal(page.image.style.backgroundColor, 'rgb(244, 244, 244)');
  assert.equal(page.dialog.style.width, '1060px');
  page.image.emit('load');
  assert.equal(page.zoom.disabled, false);
  page.viewport.clientWidth = 1028;
  page.viewport.clientHeight = 618;
  page.window.emit('resize');
  assert.equal(page.zoom.disabled, true);
});

test('unsupported dialogs preserve the direct-link fallback', () => {
  const page = setup({ supported: false });
  assert.equal(page.link.emit('click').prevented, undefined);
  assert.equal(page.link.hasAttribute('aria-haspopup'), false);
});

test('image failure offers the original link and disables zoom', () => {
  const page = setup();
  page.link.click();
  page.image.emit('error');
  assert.match(page.caption.textContent, /Open original/);
  assert.equal(page.original.href, page.link.href);
  assert.equal(page.zoom.disabled, true);
});


test('Tab and Shift+Tab stay inside the preview when zoom is unavailable', () => {
  const page = setup({ width: 340, height: 310 });
  page.link.click();
  page.image.emit('load');
  page.original.focus();
  assert.equal(page.dialog.emit('keydown', { key: 'Tab', shiftKey: true }).prevented, true);
  assert.equal(page.document.activeElement, page.viewport);
  assert.equal(page.dialog.emit('keydown', { key: 'Tab' }).prevented, true);
  assert.equal(page.document.activeElement, page.original);
});
