/**
 * Bulk Actions Component
 * Toolbar for batch operations on selected photos
 */

import { pluralize } from '../utils/html.js';
import { PhotoSetManager } from '../services/PhotoSetManager.js';

export class BulkActions {
  constructor(app) {
    this.app = app;
    this.toolbar = null;
    this.render();
  }

  render() {
    this.toolbar = document.createElement('div');
    this.toolbar.className = 'bulk-actions-toolbar';
    this.toolbar.innerHTML = `
      <div class="bulk-info">
        <span class="selection-count">0 selected</span>
        <button class="btn-clear-selection">
          <svg class="icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <line x1="18" y1="6" x2="6" y2="18"></line>
            <line x1="6" y1="6" x2="18" y2="18"></line>
          </svg>
          Clear Selection
        </button>
      </div>
      <div class="bulk-buttons">
        <button class="btn-bulk-favorite">
          <svg class="icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"></polygon>
          </svg>
          Add to Favorites
        </button>
        <button class="btn-bulk-download">
          <svg class="icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path>
            <polyline points="7 10 12 15 17 10"></polyline>
            <line x1="12" y1="15" x2="12" y2="3"></line>
          </svg>
          Download
        </button>
        <button class="btn-bulk-delete">
          <svg class="icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <polyline points="3 6 5 6 21 6"></polyline>
            <path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>
          </svg>
          Delete
        </button>
      </div>
    `;

    document.body.appendChild(this.toolbar);
    this.setupListeners();
  }

  setupListeners() {
    this.toolbar.querySelector('.btn-clear-selection').addEventListener('click', () => {
      this.app.clearSelection();
    });
    this.toolbar.querySelector('.btn-bulk-favorite').addEventListener('click', () => this.bulkFavorite());
    this.toolbar.querySelector('.btn-bulk-download').addEventListener('click', () => this.bulkDownload());
    this.toolbar.querySelector('.btn-bulk-delete').addEventListener('click', () => this.bulkDelete());
  }

  update(count) {
    this.toolbar.querySelector('.selection-count').textContent = `${count} selected`;
    this.toolbar.classList.toggle('visible', count > 0);
  }

  _getSelectedPhotoIds() {
    const photoIds = Array.from(this.app.state.selectedPhotos);
    if (photoIds.length === 0) {
      this.app.components.toast.show('No photos selected', { icon: 'ℹ️', duration: 2000 });
      return null;
    }
    return photoIds;
  }

  async bulkFavorite() {
    const photoIds = this._getSelectedPhotoIds();
    if (!photoIds) return;

    try {
      await this.app.api.post('/api/photos/bulk/favorite', {
        photoIds,
        isFavorite: true
      });
      PhotoSetManager.invalidateCache('favorites');
      await this.app.components.collectionView.loadPhotos();
      await this.app.loadStats();
      this.app.clearSelection();
      this.app.components.toast.show(
        `Added ${photoIds.length} ${pluralize(photoIds.length, 'photo')} to Favorites`,
        { icon: '⭐', duration: 2000 }
      );
    } catch (error) {
      console.error('[BulkActions] Favorite failed:', error);
      this.app.components.toast.show('Failed to add photos to favorites', { icon: '⚠️', duration: 3000 });
    }
  }

  bulkDownload() {
    const photoIds = this._getSelectedPhotoIds();
    if (!photoIds) return;

    this.app.components.toast.show(
      `Downloading ${photoIds.length} ${pluralize(photoIds.length, 'photo')}`,
      { icon: '⬇️', duration: 2000 }
    );

    photoIds.forEach(photoId => {
      window.open(`/api/photos/${photoId}/download`, '_blank');
    });
  }

  async bulkDelete() {
    const photoIds = this._getSelectedPhotoIds();
    if (!photoIds) return;

    const noun = pluralize(photoIds.length, 'photo');
    if (!confirm(`Permanently delete ${photoIds.length} ${noun}?\n\nThis cannot be undone.`)) {
      return;
    }

    try {
      await this.app.api.post('/api/photos/bulk/delete', { photoIds });
      PhotoSetManager.invalidateCache();
      await this.app.components.collectionView.loadPhotos();
      await this.app.loadStats();
      this.app.clearSelection();
      this.app.components.toast.show(
        `Deleted ${photoIds.length} ${noun}`,
        { icon: '🗑️', duration: 2000 }
      );
    } catch (error) {
      console.error('[BulkActions] Delete failed:', error);
      this.app.components.toast.show('Failed to delete photos', { icon: '⚠️', duration: 3000 });
    }
  }
}
