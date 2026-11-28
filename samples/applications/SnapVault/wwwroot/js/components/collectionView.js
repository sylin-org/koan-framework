/**
 * CollectionView Component
 * Manages the main content area header (title + view modes) and owns the active PhotoSet.
 *
 * viewState variants:
 * - { type: 'all-photos' }
 * - { type: 'favorites' }
 * - { type: 'collection', collection: {...} }
 * - { type: 'event', eventId: '...', eventName: '...' }
 * - { type: 'search', searchQuery: '...', searchAlpha: 0.5 }
 */

import { PhotoSetManager } from '../services/PhotoSetManager.js';
import { cacheIndicator } from './PhotoSetCacheIndicator.js';

export class CollectionView {
  constructor(app) {
    this.app = app;
    this.viewState = { type: 'all-photos' };
    this.photoSet = null;
  }

  async setView(viewId, options = {}) {
    if (viewId === 'all-photos') {
      this.viewState = { type: 'all-photos' };
    } else if (viewId === 'favorites') {
      this.viewState = { type: 'favorites' };
    } else if (viewId === 'event') {
      this.viewState = {
        type: 'event',
        eventId: options.eventId,
        eventName: options.name || 'Event'
      };
    } else if (viewId === 'search') {
      this.viewState = {
        type: 'search',
        searchQuery: options.query || '',
        searchAlpha: options.alpha !== undefined ? options.alpha : 0.5
      };
    } else {
      try {
        const collection = await this.app.api.get(`/api/collections/${viewId}`);
        this.viewState = {
          type: 'collection',
          collection
        };
      } catch (error) {
        console.error('[CollectionView] Failed to load collection:', error);
        this.app.components.toast.show('Failed to load collection', {
          icon: '⚠️',
          duration: 3000
        });
        this.viewState = { type: 'all-photos' };
      }
    }

    this.updateUI();
  }

  updateUI() {
    this.updateRightSidebarVisibility();
    this.renderHeader();
    this.loadPhotos();
  }

  updateRightSidebarVisibility() {
    const rightSidebar = document.querySelector('.sidebar-right');
    if (!rightSidebar) return;

    const hasSelection = (this.app.state.selectedPhotos?.size || 0) > 0;
    if (this.viewState.type === 'collection' || hasSelection) {
      rightSidebar.style.display = '';
    } else {
      rightSidebar.style.display = 'none';
    }
  }

  renderHeader() {
    const header = document.querySelector('.content-header');
    if (!header) return;

    const iconElement = header.querySelector('.collection-icon');
    const titleElement = header.querySelector('.page-title');
    if (!titleElement) return;

    this.cleanupTitleEditHandlers(titleElement);

    switch (this.viewState.type) {
      case 'all-photos':
        if (iconElement) iconElement.textContent = '📷';
        titleElement.textContent = 'All Photos';
        titleElement.contentEditable = false;
        titleElement.classList.remove('editable');
        break;

      case 'favorites':
        if (iconElement) iconElement.textContent = '⭐';
        titleElement.textContent = 'Favorites';
        titleElement.contentEditable = false;
        titleElement.classList.remove('editable');
        break;

      case 'event':
        if (iconElement) iconElement.textContent = '📅';
        titleElement.textContent = this.viewState.eventName || 'Event';
        titleElement.contentEditable = false;
        titleElement.classList.remove('editable');
        break;

      case 'search':
        if (iconElement) iconElement.textContent = '🔍';
        titleElement.textContent = `Search: "${this.viewState.searchQuery}"`;
        titleElement.contentEditable = false;
        titleElement.classList.remove('editable');
        break;

      case 'collection': {
        const { collection } = this.viewState;
        if (iconElement) iconElement.textContent = '📁';
        titleElement.textContent = collection.name;
        titleElement.contentEditable = false;
        titleElement.classList.add('editable');
        titleElement.dataset.collectionId = collection.id;
        titleElement.dataset.originalName = collection.name;
        this.attachTitleEditHandlers(titleElement);
        break;
      }

      default:
        console.warn('[CollectionView] Unknown view type:', this.viewState.type);
    }

    if (this.app.components.contextPanel) {
      this.app.components.contextPanel.update();
    }
  }

  attachTitleEditHandlers(titleElement) {
    const collectionId = titleElement.dataset.collectionId;
    const originalName = titleElement.dataset.originalName;

    const clickHandler = () => {
      if (titleElement.contentEditable === 'true') return;
      titleElement.contentEditable = true;
      titleElement.focus();
      setTimeout(() => {
        const range = document.createRange();
        range.selectNodeContents(titleElement);
        const sel = window.getSelection();
        sel.removeAllRanges();
        sel.addRange(range);
      }, 0);
    };

    const blurHandler = async () => {
      const newName = titleElement.textContent.trim();
      titleElement.contentEditable = false;
      titleElement.textContent = newName || originalName;

      if (newName && newName !== originalName) {
        try {
          await this.app.api.put(`/api/collections/${collectionId}`, { name: newName });
          titleElement.dataset.originalName = newName;
          if (this.viewState.type === 'collection') {
            this.viewState.collection.name = newName;
          }

          if (this.app.components.collectionsSidebar) {
            await this.app.components.collectionsSidebar.loadCollections();
            this.app.components.collectionsSidebar.render();
          }

          if (this.app.components.contextPanel) {
            this.app.components.contextPanel.update();
          }

          this.app.components.toast.show(`Renamed to "${newName}"`, {
            icon: '✏️',
            duration: 2000
          });
        } catch (error) {
          console.error('[CollectionView] Failed to rename collection:', error);
          titleElement.textContent = originalName;
          this.app.components.toast.show('Failed to rename collection', {
            icon: '⚠️',
            duration: 3000
          });
        }
      } else if (!newName) {
        titleElement.textContent = originalName;
      }
    };

    const keydownHandler = (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        titleElement.blur();
      } else if (e.key === 'Escape') {
        titleElement.contentEditable = false;
        titleElement.textContent = originalName;
        titleElement.blur();
      }
    };

    titleElement._clickHandler = clickHandler;
    titleElement._blurHandler = blurHandler;
    titleElement._keydownHandler = keydownHandler;

    titleElement.addEventListener('click', clickHandler);
    titleElement.addEventListener('blur', blurHandler);
    titleElement.addEventListener('keydown', keydownHandler);
  }

  cleanupTitleEditHandlers(titleElement) {
    if (titleElement._clickHandler) {
      titleElement.removeEventListener('click', titleElement._clickHandler);
      delete titleElement._clickHandler;
    }
    if (titleElement._blurHandler) {
      titleElement.removeEventListener('blur', titleElement._blurHandler);
      delete titleElement._blurHandler;
    }
    if (titleElement._keydownHandler) {
      titleElement.removeEventListener('keydown', titleElement._keydownHandler);
      delete titleElement._keydownHandler;
    }

    delete titleElement.dataset.collectionId;
    delete titleElement.dataset.originalName;
  }

  async loadPhotos() {
    try {
      if (this.photoSet) {
        this.photoSet.clear();
        this.photoSet = null;
      }

      const definition = this.getSetDefinition();
      this.photoSet = new PhotoSetManager(definition, this.app.api);
      this._setupCacheEventListeners();

      await this.photoSet.initializeForGrid(0);

      this.app.state.photos = this.photoSet.getPhotosInWindow();
      this.app.state.totalPhotosCount = this.photoSet.totalCount;
      this.app.state.hasMorePages = this.app.state.photos.length < this.photoSet.totalCount;

      this.app.components.grid.render();
      this.app.updateLibraryCounts();
      this.app.updateStatusBar();
    } catch (error) {
      console.error('[CollectionView] Failed to load photos:', error);
      this.app.components.toast.show('Failed to load photos', {
        icon: '⚠️',
        duration: 3000
      });
    }
  }

  _setupCacheEventListeners() {
    if (!this.photoSet) return;

    this.photoSet.on('cacheLoaded', (data) => {
      cacheIndicator.showCacheInfo(data);
    });

    this.photoSet.on('refreshStart', () => {
      cacheIndicator.showRefreshing();
    });

    this.photoSet.on('refreshComplete', (data) => {
      cacheIndicator.hideRefreshing();

      if (data.changes && data.changes.hasChanges) {
        cacheIndicator.showChanges(data.changes, () => {
          this.app.state.photos = this.photoSet.getPhotosInWindow();
          this.app.state.totalPhotosCount = this.photoSet.totalCount;
          this.app.components.grid.render();
          this.app.updateLibraryCounts();
          this.app.updateStatusBar();
        });
      }
    });

    this.photoSet.on('refreshError', () => {
      cacheIndicator.hideRefreshing();
    });
  }

  getPhotoSet() {
    return this.photoSet;
  }

  getSetDefinition() {
    const definition = {
      type: this.viewState.type,
      id: this.viewState.collection?.id || null,
      eventId: this.viewState.type === 'event' ? (this.viewState.eventId || null) : null,
      filters: null,
      sortBy: 'capturedAt',
      sortOrder: 'desc',
      searchQuery: null,
      searchAlpha: 0.5
    };

    if (this.viewState.type === 'search') {
      definition.searchQuery = this.viewState.searchQuery;
      definition.searchAlpha = this.viewState.searchAlpha;
    }

    return definition;
  }
}
