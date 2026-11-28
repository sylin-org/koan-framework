/**
 * SnapVault — granted-client proofing gallery.
 *
 * The flow: a client opens their event link while signed in as the durable identity the studio granted. Their
 * every API/media request carries that selector; the server-side Web context contributor validates the durable grant
 * before contributing the request's tenant and photo filter. The selector is evidence, never authority.
 */
import { API } from './api.js';

const api = new API();
const statusEl = document.getElementById('status');
const galleryEl = document.getElementById('gallery');
let activeEventId = '';

async function main() {
  const eventId = new URLSearchParams(location.search).get('event');
  if (!eventId) {
    statusEl.textContent = 'This gallery link is missing its event.';
    return;
  }

  activeEventId = eventId;
  await loadGallery(eventId);
}

async function loadGallery(eventId) {
  let photos;
  try {
    const res = await api.post(scoped('/api/photosets/query'), {
      startIndex: 0,
      count: 500,
      definition: { context: 'event', eventId }
    });
    photos = res.photos || [];
  } catch (error) {
    statusEl.textContent = `Could not load your photos (${error?.message ?? 'error'}).`;
    return;
  }

  if (photos.length === 0) {
    statusEl.textContent = 'Your studio has not added any photos to this gallery yet.';
    return;
  }

  statusEl.hidden = true;
  galleryEl.hidden = false;
  galleryEl.innerHTML = photos.map(renderCard).join('');
  galleryEl.querySelectorAll('.pick').forEach(btn => btn.addEventListener('click', () => toggleSelect(btn)));
  galleryEl.querySelectorAll('.stars button').forEach(btn => btn.addEventListener('click', () => rate(btn)));
}

function renderCard(photo) {
  const id = escapeAttr(photo.id);
  return `
    <figure class="guest-card" data-photo="${id}">
      <img loading="lazy" src="${scoped(`/media/${id}/gallery`)}" alt="${escapeAttr(photo.fileName || photo.originalFileName || 'Photo')}">
      <figcaption>
        <button class="pick" type="button" aria-pressed="false" data-photo="${id}">☆ Select</button>
        <span class="stars" role="group" aria-label="Rate this photo">
          ${[1, 2, 3, 4, 5].map(n => `<button type="button" data-photo="${id}" data-value="${n}" aria-label="${n} star">★</button>`).join('')}
        </span>
      </figcaption>
    </figure>`;
}

async function toggleSelect(btn) {
  const photoId = btn.dataset.photo;
  const next = btn.getAttribute('aria-pressed') !== 'true';
  try {
    await api.post(scoped(`/api/proofing/${photoId}`), { selected: next });
    btn.setAttribute('aria-pressed', String(next));
    btn.textContent = next ? '★ Selected' : '☆ Select';
    btn.closest('.guest-card')?.classList.toggle('selected', next);
  } catch (error) {
    console.error('[guest] select failed', error);
  }
}

async function rate(btn) {
  const photoId = btn.dataset.photo;
  const value = parseInt(btn.dataset.value, 10);
  try {
    await api.post(scoped(`/api/proofing/${photoId}`), { rating: value });
    const stars = [...btn.parentElement.querySelectorAll('button')];
    stars.forEach((star, index) => star.classList.toggle('on', index < value));
  } catch (error) {
    console.error('[guest] rate failed', error);
  }
}

function escapeAttr(value) {
  const div = document.createElement('div');
  div.textContent = value ?? '';
  return div.innerHTML.replace(/"/g, '&quot;');
}

function scoped(path) {
  const separator = path.includes('?') ? '&' : '?';
  return `${path}${separator}event=${encodeURIComponent(activeEventId)}`;
}

main();
