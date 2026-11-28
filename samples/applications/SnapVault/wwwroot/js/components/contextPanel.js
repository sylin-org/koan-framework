/**
 * Context Panel Component
 * Right sidebar that transforms based on application state:
 * - Collection Properties & Actions: When viewing a collection
 * - Selection Actions: When photos are selected
 */

import { escapeHtml, pluralize } from '../utils/html.js';
import { PhotoSetManager } from '../services/PhotoSetManager.js';

export class ContextPanel {
  constructor(app) {
    this.app = app;
    this.container = document.querySelector('.sidebar-right');
  }

  update() {
    if (!this.container) return;

    const { viewState } = this.app.components.collectionView;
    const selectionCount = this.app.state.selectedPhotos.size;

    if (viewState.type === 'collection') {
      this.container.style.display = '';
      this.renderCollectionView(viewState.collection, selectionCount);
    } else if (selectionCount > 0) {
      this.container.style.display = '';
      this.renderSelectionActions(selectionCount, true);
    } else {
      this.container.innerHTML = '<div class="context-panel-empty"></div>';
      this.container.style.display = 'none';
    }
  }

  renderCollectionView(collection, selectionCount) {
    const photoCount = collection.photoCount || 0;
    const panelContent = document.createElement('div');
    panelContent.className = 'panel-content';

    const detailsSection = document.createElement('section');
    detailsSection.className = 'panel-section';
    detailsSection.innerHTML = `
      <h3>Details</h3>
      <div class="metadata-grid">
        <div class="metadata-item">
          <span class="label">Name</span>
          <span class="value">${escapeHtml(collection.name)}</span>
        </div>
        <div class="metadata-item">
          <span class="label">Capacity</span>
          <span class="value">${photoCount} / 2,048 photos</span>
        </div>
        <div class="metadata-item">
          <span class="label">Type</span>
          <span class="value">Manual Collection</span>
        </div>
        <div class="metadata-item">
          <span class="label">Created</span>
          <span class="value">${escapeHtml(this.formatDate(collection.createdAt))}</span>
        </div>
      </div>
    `;
    panelContent.appendChild(detailsSection);

    const actionsSection = document.createElement('section');
    actionsSection.className = 'panel-section';
    actionsSection.innerHTML = '<h3>Actions</h3><div class="actions-grid"></div>';
    const actionsGrid = actionsSection.querySelector('.actions-grid');

    actionsGrid.appendChild(this._createActionButton({
      label: 'Rename Collection',
      icon: '<path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"></path><path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z"></path>',
      onClick: () => {
        const titleEl = document.querySelector('.content-header .page-title.editable');
        titleEl?.click();
      }
    }));

    actionsGrid.appendChild(this._createActionButton({
      label: 'Delete Collection',
      destructive: true,
      icon: '<polyline points="3 6 5 6 21 6"></polyline><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>',
      onClick: async () => {
        const detail = photoCount > 0
          ? `This collection contains ${photoCount} ${pluralize(photoCount, 'photo')}. The photos will not be deleted, only the collection.`
          : 'This collection is empty.';
        if (!confirm(`Delete collection "${collection.name}"?\n\n${detail}\n\nThis action cannot be undone.`)) {
          return;
        }
        try {
          await this.app.components.collectionsSidebar?.deleteCollection(collection.id);
        } catch {
          this.app.components.toast.show('Failed to delete collection', { icon: '⚠️', duration: 3000 });
        }
      }
    }));

    panelContent.appendChild(actionsSection);

    if (selectionCount > 0) {
      panelContent.appendChild(this.createSelectionActionsSection(selectionCount, false));
    }

    this.container.innerHTML = '';
    this.container.appendChild(panelContent);
  }

  renderSelectionActions(count, allowDelete = true) {
    const panelContent = document.createElement('div');
    panelContent.className = 'panel-content';
    panelContent.appendChild(this.createSelectionActionsSection(count, allowDelete));

    this.container.innerHTML = '';
    this.container.appendChild(panelContent);
  }

  createSelectionActionsSection(count, allowDelete = true) {
    const { viewState } = this.app.components.collectionView;
    const isInCollection = viewState.type === 'collection';
    const isInFavorites = viewState.type === 'favorites';

    const section = document.createElement('section');
    section.className = 'panel-section';
    section.innerHTML = `<h3>${count} ${pluralize(count, 'Photo')} Selected</h3><div class="actions-grid"></div>`;
    const grid = section.querySelector('.actions-grid');

    grid.appendChild(this._createActionButton({
      label: 'Add to Favorites',
      icon: '<polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"></polygon>',
      onClick: () => this._favoriteSelected(true)
    }));

    if (isInFavorites) {
      grid.appendChild(this._createActionButton({
        label: 'Remove from Favorites',
        icon: '<line x1="18" y1="6" x2="6" y2="18"></line><line x1="6" y1="6" x2="18" y2="18"></line>',
        onClick: () => this._favoriteSelected(false)
      }));
    }

    if (isInCollection) {
      grid.appendChild(this._createActionButton({
        label: 'Remove from Collection',
        icon: '<line x1="18" y1="6" x2="6" y2="18"></line><line x1="6" y1="6" x2="18" y2="18"></line>',
        onClick: () => this._removeFromCollection(viewState.collection.id)
      }));
    }

    grid.appendChild(this._createActionButton({
      label: `Download (${count})`,
      icon: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="7 10 12 15 17 10"></polyline><line x1="12" y1="15" x2="12" y2="3"></line>',
      onClick: () => this._downloadSelected()
    }));

    if (allowDelete) {
      grid.appendChild(this._createActionButton({
        label: `Delete (${count})`,
        destructive: true,
        icon: '<polyline points="3 6 5 6 21 6"></polyline><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>',
        onClick: () => this._deleteSelected()
      }));
    }

    return section;
  }

  _createActionButton({ label, icon, destructive = false, onClick }) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = destructive ? 'btn-action btn-destructive' : 'btn-action';
    btn.innerHTML = `
      <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true">
        ${icon}
      </svg>
      <span class="action-label">${escapeHtml(label)}</span>
    `;
    btn.addEventListener('click', onClick);
    return btn;
  }

  _selectedIds() {
    return Array.from(this.app.state.selectedPhotos);
  }

  async _favoriteSelected(isFavorite) {
    const photoIds = this._selectedIds();
    if (photoIds.length === 0) return;

    try {
      await this.app.api.post('/api/photos/bulk/favorite', { photoIds, isFavorite });
      PhotoSetManager.invalidateCache('favorites');
      for (const id of photoIds) {
        const photo = this.app.state.photos.find(p => p.id === id);
        if (photo) photo.isFavorite = isFavorite;
      }
      if (!isFavorite && this.app.components.collectionView.viewState.type === 'favorites') {
        await this.app.components.collectionView.loadPhotos();
      } else {
        this.app.components.grid.render();
      }
      await this.app.loadStats();
      this.app.clearSelection();
      const verb = isFavorite ? 'Added' : 'Removed';
      const prep = isFavorite ? 'to' : 'from';
      this.app.components.toast.show(
        `${verb} ${photoIds.length} ${pluralize(photoIds.length, 'photo')} ${prep} Favorites`,
        { icon: '⭐', duration: 2000 }
      );
    } catch (error) {
      console.error('[ContextPanel] Failed to update favorites:', error);
      this.app.components.toast.show('Failed to update favorites', { icon: '⚠️', duration: 3000 });
    }
  }

  async _removeFromCollection(collectionId) {
    const photoIds = this._selectedIds();
    if (photoIds.length === 0) return;

    try {
      await this.app.api.post(`/api/collections/${collectionId}/photos/remove`, { photoIds });
      PhotoSetManager.invalidateCache('collection');
      await this.app.components.collectionView.loadPhotos();
      if (this.app.components.collectionsSidebar) {
        await this.app.components.collectionsSidebar.loadCollections();
        this.app.components.collectionsSidebar.render();
      }
      this.app.clearSelection();
      this.app.components.toast.show(
        `Removed ${photoIds.length} ${pluralize(photoIds.length, 'photo')} from collection`,
        { icon: '✓', duration: 2000 }
      );
    } catch (error) {
      console.error('[ContextPanel] Failed to remove photos from collection:', error);
      this.app.components.toast.show('Failed to remove photos', { icon: '⚠️', duration: 3000 });
    }
  }

  _downloadSelected() {
    const photoIds = this._selectedIds();
    if (photoIds.length === 0) return;

    this.app.components.toast.show(
      `Downloading ${photoIds.length} ${pluralize(photoIds.length, 'photo')}`,
      { icon: '⬇️', duration: 2000 }
    );
    photoIds.forEach(id => window.open(`/api/photos/${id}/download`, '_blank'));
  }

  async _deleteSelected() {
    const photoIds = this._selectedIds();
    if (photoIds.length === 0) return;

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
      console.error('[ContextPanel] Failed to delete photos:', error);
      this.app.components.toast.show('Failed to delete photos', { icon: '⚠️', duration: 3000 });
    }
  }

  formatDate(dateString) {
    if (!dateString) return '—';
    return new Date(dateString).toLocaleString('en-US', {
      month: 'long',
      day: 'numeric',
      year: 'numeric',
      hour: 'numeric',
      minute: '2-digit'
    });
  }
}
