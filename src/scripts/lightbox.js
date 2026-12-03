const dialog = document.querySelector('#screenshot-lightbox');

if (dialog?.showModal) {
  const image = dialog.querySelector('[data-lightbox-image]');
  const caption = dialog.querySelector('[data-lightbox-caption]');
  const viewport = dialog.querySelector('[data-lightbox-viewport]');
  const zoom = dialog.querySelector('[data-lightbox-zoom]');
  const original = dialog.querySelector('[data-lightbox-original]');
  let opener;
  let backdropPressed = false;

  function setZoom(zoomed) {
    dialog.toggleAttribute('data-zoomed', zoomed);
    zoom.setAttribute('aria-pressed', String(zoomed));
    zoom.textContent = zoomed ? 'Fit image' : 'Actual size';
    viewport.scrollLeft = viewport.scrollTop = 0;
  }

  function updateZoom() {
    if (!dialog.open) return;
    const padding = 2 * (parseFloat(image.style.padding) || 0);
    zoom.disabled = image.naturalWidth + padding <= viewport.clientWidth && image.naturalHeight + padding <= viewport.clientHeight;
    dialog.toggleAttribute('data-zoomable', !zoom.disabled);
    if (zoom.disabled) setZoom(false);
  }

  for (const link of document.querySelectorAll('a[data-lightbox]')) {
    link.setAttribute('aria-haspopup', 'dialog');
    link.addEventListener('click', (event) => {
      if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      const thumbnail = link.querySelector('img');
      if (!thumbnail) return;
      event.preventDefault();
      opener = link;
      image.width = Number(thumbnail.getAttribute('width'));
      image.height = Number(thumbnail.getAttribute('height'));
      image.alt = thumbnail.alt;
      const presentation = window.getComputedStyle(thumbnail);
      image.style.padding = presentation.padding;
      image.style.backgroundColor = presentation.backgroundColor;
      image.src = original.href = link.href;
      caption.textContent = link.closest('figure')?.querySelector('figcaption')?.textContent.trim() || thumbnail.alt;
      const padding = 2 * (parseFloat(image.style.padding) || 0);
      dialog.style.width = Math.max(640, image.width + padding + 32) + 'px';
      zoom.disabled = true;
      dialog.removeAttribute('data-zoomable');
      setZoom(false);
      dialog.showModal();
    });
  }

  zoom.addEventListener('click', () => setZoom(!dialog.hasAttribute('data-zoomed')));
  image.addEventListener('click', () => { if (!zoom.disabled) zoom.click(); });
  image.addEventListener('load', updateZoom);
  image.addEventListener('error', () => {
    caption.textContent = 'This screenshot could not be loaded. Use Open original to try again.';
    zoom.disabled = true;
    dialog.removeAttribute('data-zoomable');
  });
  window.addEventListener('resize', updateZoom);
  dialog.querySelector('[data-lightbox-close]').addEventListener('click', () => dialog.close());
  dialog.addEventListener('keydown', (event) => {
    if (event.key !== 'Tab') return;
    const controls = [...dialog.querySelectorAll('button:not(:disabled), a[href], [tabindex="0"]')];
    const first = controls[0];
    const last = controls.at(-1);
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  });
  dialog.addEventListener('pointerdown', (event) => { backdropPressed = event.target === dialog; });
  dialog.addEventListener('click', (event) => { if (backdropPressed && event.target === dialog) dialog.close(); });
  dialog.addEventListener('close', () => {
    image.removeAttribute('src');
    setZoom(false);
    opener?.focus({ preventScroll: true });
  });
}
