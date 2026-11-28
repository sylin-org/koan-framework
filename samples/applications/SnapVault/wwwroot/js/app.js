/**
 * SnapVault Professional Edition
 * Main Application Entry Point
 */

import { PhotoGrid } from './components/grid.js';
import { SearchBar } from './components/search.js';
import { Lightbox } from './components/lightbox.js';
import { UploadModal } from './components/upload.js';
import { ProcessMonitor } from './components/processMonitor.js';
import { Timeline } from './components/timeline.js';
import { KeyboardShortcuts } from './components/keyboard.js';
import { BulkActions } from './components/bulkActions.js';
import { ContextPanel } from './components/contextPanel.js';
import { Toast } from './components/toast.js';
import { CollectionsSidebar } from './components/collectionsSidebar.js';
import { PhotoSelection } from './components/photoSelection.js';
import { DragDropManager } from './components/dragDropManager.js';
import { CollectionView } from './components/collectionView.js';
import { SideRail } from './components/sideRail.js';
import { API } from './api.js';
import { VIEW_PRESETS, migrateOldDensity } from './viewPresets.js';
import { escapeHtml } from './utils/html.js';

class SnapVaultApp {
  constructor() {
    this.currentWorkspace = 'gallery';
    this.components = {};

    this.migrateUserPreferences();

    this.state = {
      photos: [],
      selectedPhotos: new Set(),
      hasMorePages: false,
      totalPhotosCount: 0,
      favoritesCount: 0,
      loadingMore: false,
      viewPreset: this.loadViewPreset(),
      events: []
    };
  }

  migrateUserPreferences() {
    const oldDensity = localStorage.getItem('snapvault-density');
    if (oldDensity && !localStorage.getItem('snapvault-view-preset')) {
      const newPreset = migrateOldDensity(parseInt(oldDensity, 10));
      localStorage.setItem('snapvault-view-preset', newPreset);
      localStorage.removeItem('snapvault-density');
    }
  }

  loadViewPreset() {
    const saved = localStorage.getItem('snapvault-view-preset');
    return (saved && VIEW_PRESETS[saved]) ? saved : 'comfortable';
  }

  setStateCounts(totalPhotos, favorites) {
    this.state.totalPhotosCount = totalPhotos ?? 0;
    this.state.favoritesCount = favorites ?? 0;
    this.updateLibraryBadges({
      totalPhotos: this.state.totalPhotosCount,
      favorites: this.state.favoritesCount
    });
  }

  async loadStats() {
    try {
      const stats = await this.api.get('/api/photos/stats');
      this.setStateCounts(stats.totalPhotos, stats.favorites);
    } catch (error) {
      console.error('[loadStats] Failed to load stats:', error);
    }
  }

  updateLibraryBadges(counts) {
    document.querySelectorAll('.library-section .sidebar-item').forEach(item => {
      const labelElement = item.querySelector('.item-label');
      const badgeElement = item.querySelector('.item-badge');
      if (!labelElement || !badgeElement) return;

      const label = labelElement.textContent;
      if (label === 'All Photos') {
        badgeElement.textContent = counts.totalPhotos || 0;
      } else if (label === 'Favorites') {
        badgeElement.textContent = counts.favorites || 0;
      }
    });
  }

  get photos() {
    return this.state.photos;
  }

  async init() {
    this.api = new API();
    await this.loadStats();

    this.components.toast = new Toast();
    this.components.grid = new PhotoGrid(this);
    this.components.search = new SearchBar(this);
    this.components.lightbox = new Lightbox(this);
    this.components.upload = new UploadModal(this);
    this.components.processMonitor = new ProcessMonitor(this);
    this.components.timeline = new Timeline(this);
    this.components.keyboard = new KeyboardShortcuts(this);
    this.components.bulkActions = new BulkActions(this);
    this.components.contextPanel = new ContextPanel(this);

    this.components.collectionsSidebar = new CollectionsSidebar(this);
    this.components.photoSelection = new PhotoSelection(this);
    this.components.dragDrop = new DragDropManager(this);
    this.components.collectionView = new CollectionView(this);
    this.components.sideRail = new SideRail(this);
    void this.components.sideRail.init();

    this.setupWorkspaceNavigation();
    this.setupViewPresetControls();
    this.setupUploadButtons();
    this.setupLibraryNavigation();
    this.setupDragAndDrop();

    await this.loadEvents();
    await this.components.collectionsSidebar.init();
    this.components.photoSelection.init();
    this.components.dragDrop.init();

    await this.components.collectionView.setView('all-photos');
    this.components.grid.enableInfiniteScroll();
  }

  setupWorkspaceNavigation() {
    document.querySelectorAll('.workspace-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        this.switchWorkspace(btn.dataset.workspace);
      });
    });
  }

  switchWorkspace(workspace) {
    document.querySelectorAll('.workspace-btn').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.workspace === workspace);
    });
    document.querySelectorAll('.workspace').forEach(ws => {
      ws.classList.toggle('active', ws.dataset.workspace === workspace);
    });

    this.currentWorkspace = workspace;
    if (workspace === 'timeline') {
      this.components.timeline.render();
    }
  }

  setupViewPresetControls() {
    const currentPreset = this.state.viewPreset;
    document.querySelectorAll('.view-toggle').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.preset === currentPreset);
      btn.addEventListener('click', () => this.setViewPreset(btn.dataset.preset));
    });
  }

  async setViewPreset(presetId) {
    if (!VIEW_PRESETS[presetId]) return;

    this.components.grid.disableInfiniteScroll();
    this.state.viewPreset = presetId;
    localStorage.setItem('snapvault-view-preset', presetId);

    document.querySelectorAll('.view-toggle').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.preset === presetId);
    });

    this.components.grid.updatePreset();
    setTimeout(() => {
      this.components.grid.enableInfiniteScroll();
    }, 500);
  }

  setupUploadButtons() {
    document.querySelectorAll('.btn-upload, .btn-upload-empty').forEach(btn => {
      btn.addEventListener('click', () => this.components.upload.open());
    });
  }

  setupLibraryNavigation() {
    const libraryItems = document.querySelectorAll('.library-section .sidebar-item');
    libraryItems.forEach(item => {
      item.addEventListener('click', () => {
        const label = item.querySelector('.item-label').textContent;

        libraryItems.forEach(i => i.classList.remove('active'));
        item.classList.add('active');

        document.querySelectorAll('.collection-item, .events-section .sidebar-item')
          .forEach(el => el.classList.remove('active'));

        if (label === 'All Photos') {
          this.components.collectionView.setView('all-photos');
        } else if (label === 'Favorites') {
          this.components.collectionView.setView('favorites');
        }
      });
    });
  }

  async loadMorePhotos() {
    if (!this.state.hasMorePages || this.state.loadingMore) return;

    try {
      this.state.loadingMore = true;
      const photoSet = this.components.collectionView.getPhotoSet();
      if (!photoSet) return;

      const nextStartIndex = this.state.photos.length;
      const response = await photoSet.loadWindow(nextStartIndex, 50);

      if (response && response.photos && response.photos.length > 0) {
        this.state.photos.push(...response.photos);
        this.state.favoritesCount = this.state.photos.filter(p => p.isFavorite).length;

        this.components.grid.appendPhotos(response.photos);
        this.updateLibraryCounts();
        this.updateStatusBar();

        this.state.hasMorePages = this.state.photos.length < photoSet.totalCount;
      } else {
        this.state.hasMorePages = false;
      }
    } catch (error) {
      console.error('[App] Failed to load more photos:', error);
      this.components.toast.show('Failed to load more photos', { icon: '⚠️', duration: 3000 });
    } finally {
      this.state.loadingMore = false;
    }
  }

  async loadEvents() {
    try {
      const response = await this.api.get('/api/events');
      this.state.events = response || [];
      this.renderEvents();
    } catch (error) {
      console.error('Failed to load events:', error);
      this.components.toast.show('Failed to load events', { icon: '⚠️', duration: 3000 });
    }
  }

  updateStatusBar() {
    const statusBar = document.querySelector('.status-bar .status-text');
    if (!statusBar) return;

    const loadedCount = this.state.photos.length;
    const totalCount = this.state.totalPhotosCount;

    if (totalCount > 0 && loadedCount < totalCount) {
      statusBar.textContent = `${loadedCount} out of ${totalCount} photos`;
    } else if (totalCount > 0) {
      statusBar.textContent = `${totalCount} photos`;
    } else {
      statusBar.textContent = `${loadedCount} photos`;
    }
  }

  updateLibraryCounts() {
    const allCount = this.state.totalPhotosCount || 0;
    const { viewState } = this.components.collectionView || {};
    const favoritesCount = viewState?.type === 'all-photos'
      ? this.state.photos.filter(p => p.isFavorite).length
      : this.state.favoritesCount || 0;

    this.updateLibraryBadges({ totalPhotos: allCount, favorites: favoritesCount });
  }

  renderEvents() {
    const container = document.querySelector('.events-list');
    if (!container) return;

    if (this.state.events.length === 0) {
      container.innerHTML = '<p class="empty-state">No events yet</p>';
      return;
    }

    container.innerHTML = this.state.events.map(event => `
      <div class="sidebar-item-row" style="display:flex;align-items:center;gap:4px">
        <button class="sidebar-item" data-event-id="${event.id}" style="flex:1;min-width:0">
          <svg class="item-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
            <rect x="3" y="4" width="18" height="18" rx="2" ry="2"></rect>
            <line x1="16" y1="2" x2="16" y2="6"></line>
            <line x1="8" y1="2" x2="8" y2="6"></line>
            <line x1="3" y1="10" x2="21" y2="10"></line>
          </svg>
          <span class="item-label">${escapeHtml(event.name)}</span>
          <span class="item-badge">${event.photoCount || 0}</span>
        </button>
        <button class="share-gallery" data-share-event="${event.id}" title="Share this gallery with a client"
                style="background:none;border:none;cursor:pointer;color:inherit;opacity:.6;padding:4px">🔗</button>
      </div>
    `).join('');

    container.querySelectorAll('.sidebar-item[data-event-id]').forEach(item => {
      item.addEventListener('click', () => {
        void this.selectEvent(item.dataset.eventId);
      });
    });

    container.querySelectorAll('.share-gallery[data-share-event]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        this.shareEventGallery(btn.dataset.shareEvent);
      });
    });
  }

  async selectEvent(eventId, eventName = null) {
    document.querySelectorAll('.library-section .sidebar-item, .collection-item, .events-section .sidebar-item')
      .forEach(el => el.classList.remove('active'));

    const targetBtn = document.querySelector(`.events-section .sidebar-item[data-event-id="${eventId}"]`);
    if (targetBtn) {
      targetBtn.classList.add('active');
    }

    const event = this.state.events.find(e => e.id === eventId);
    const name = eventName || event?.name || 'Event';

    await this.components.collectionView.setView('event', { eventId, name });
  }

  async shareEventGallery(eventId) {
    const identityId = window.prompt('Client identity ID — they must already exist as a durable person:');
    if (!identityId) return;
    try {
      const res = await this.api.post('/api/gallery/grant', { eventId, identityId: identityId.trim() });
      const link = `${window.location.origin}/guest.html?event=${encodeURIComponent(res.eventId)}`;
      this.components.toast?.show('Gallery access granted', { icon: '🔗', duration: 2500 });
      window.prompt('Share this link with the client (they must sign in as the granted identity):', link);
    } catch (error) {
      this.components.toast?.show(`Failed to grant access: ${error?.message ?? 'error'}`, { icon: '⚠️', duration: 3500 });
    }
  }

  async favoritePhoto(photoId) {
    const photo = this.state.photos.find(p => p.id === photoId);
    if (!photo) return;

    photo.isFavorite = !photo.isFavorite;
    this.state.favoritesCount = this.state.photos.filter(p => p.isFavorite).length;

    this.components.grid.updatePhotoCard(photoId, photo);
    this.updateLibraryCounts();

    try {
      await this.api.post(`/api/photos/${photoId}/favorite`);
      this.components.toast.show(photo.isFavorite ? 'Added to favorites' : 'Removed from favorites', {
        icon: '⭐',
        duration: 2000
      });
    } catch (error) {
      photo.isFavorite = !photo.isFavorite;
      this.state.favoritesCount = this.state.photos.filter(p => p.isFavorite).length;

      this.components.grid.updatePhotoCard(photoId, photo);
      this.updateLibraryCounts();

      this.components.toast.show('Failed to update favorite', {
        icon: '⚠️',
        duration: 5000,
        actions: [{
          label: 'Retry',
          onClick: () => this.favoritePhoto(photoId)
        }]
      });
    }
  }

  async ratePhoto(photoId, rating) {
    const photo = this.state.photos.find(p => p.id === photoId);
    if (!photo) return;

    const oldRating = photo.rating;
    photo.rating = rating;
    this.components.grid.updatePhotoCard(photoId, photo);

    try {
      await this.api.post(`/api/photos/${photoId}/rate`, { rating });
    } catch (error) {
      photo.rating = oldRating;
      this.components.grid.updatePhotoCard(photoId, photo);
      this.components.toast.show('Failed to update rating', { icon: '⚠️', duration: 5000 });
    }
  }

  clearSelection() {
    this.state.selectedPhotos.forEach(photoId => {
      const card = this.components.grid.photoCards.get(photoId);
      if (card) {
        card.classList.remove('selected');
        const indicator = card.querySelector('.selection-indicator');
        if (indicator) indicator.style.display = 'none';
      }
    });

    this.state.selectedPhotos.clear();
    document.querySelector('.sidebar-left')?.classList.remove('photos-selected');
    this.components.bulkActions.update(0);
    this.components.contextPanel?.update();
  }

  setupDragAndDrop() {
    const mainContent = document.querySelector('.main-content');
    if (!mainContent) return;

    let dragCounter = 0;

    ['dragenter', 'dragover', 'dragleave', 'drop'].forEach(eventName => {
      document.body.addEventListener(eventName, (e) => {
        e.preventDefault();
        e.stopPropagation();
      });
    });

    mainContent.addEventListener('dragenter', (e) => {
      dragCounter++;
      const isInternalPhotoDrag = e.dataTransfer.types.includes('text/plain');
      if (e.dataTransfer.types.includes('Files') && !isInternalPhotoDrag) {
        mainContent.classList.add('drag-over');
      }
    });

    mainContent.addEventListener('dragover', (e) => {
      const isInternalPhotoDrag = e.dataTransfer.types.includes('text/plain');
      if (e.dataTransfer.types.includes('Files') && !isInternalPhotoDrag) {
        e.dataTransfer.dropEffect = 'copy';
        mainContent.classList.add('drag-over');
      }
    });

    mainContent.addEventListener('dragleave', () => {
      dragCounter--;
      if (dragCounter === 0) {
        mainContent.classList.remove('drag-over');
      }
    });

    mainContent.addEventListener('drop', (e) => {
      dragCounter = 0;
      mainContent.classList.remove('drag-over');

      const isInternalPhotoDrag = e.dataTransfer.types.includes('text/plain');
      const files = e.dataTransfer.files;

      if (files.length > 0 && !isInternalPhotoDrag) {
        this.components.upload.open(files);
      }
    });
  }
}

if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', () => {
    window.app = new SnapVaultApp();
    window.app.init();
  });
} else {
  window.app = new SnapVaultApp();
  window.app.init();
}
