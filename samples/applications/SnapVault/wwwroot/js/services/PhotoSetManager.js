/**
 * PhotoSet Manager
 * Main coordinator for unbounded photo navigation
 *
 * Manages a virtual "set" of photos (All Photos, Collection, Favorites, Event, Search)
 * with efficient sliding window caching and intelligent preloading.
 */

import { SlidingWindow } from './SlidingWindow.js';
import { ImagePreloader } from './ImagePreloader.js';
import { photoSetCache } from './PhotoSetCache.js';

export class PhotoSetManager {
  constructor(definition, api) {
    this.definition = definition;
    this.api = api;

    this.window = new SlidingWindow({
      windowSize: 200,
      centerOffset: 100,
      preloadThreshold: 20
    });

    this.preloader = new ImagePreloader({
      maxCachedImages: 20,
      tier2Range: 1,
      tier3Range: 5,
      tier4Range: 20
    });

    this.sessionId = null;
    this.currentIndex = -1;
    this.currentPhoto = null;
    this.totalCount = 0;
    this.isInitialized = false;
    this.listeners = new Map();
  }

  _buildRequestDefinition() {
    return {
      context: this.definition.type,
      searchQuery: this.definition.searchQuery,
      searchAlpha: this.definition.searchAlpha,
      collectionId: this.definition.id,
      eventId: this.definition.eventId,
      sortBy: this.definition.sortBy || 'capturedAt',
      sortOrder: this.definition.sortOrder || 'desc'
    };
  }

  async initialize(startPhotoId) {
    const response = await this.loadWindow(0, 200);
    this.totalCount = response.totalCount;

    let foundIndex = -1;
    for (const [index, photo] of this.window.cache.entries()) {
      if (photo.id === startPhotoId) {
        foundIndex = index;
        break;
      }
    }

    if (foundIndex === -1) {
      const indexData = await this.getPhotoIndex(startPhotoId);
      foundIndex = indexData.index;
      await this.loadWindow(foundIndex);
    }

    this.currentIndex = foundIndex;
    this.currentPhoto = this.window.get(this.currentIndex);
    await this.preloader.preload(this, this.currentIndex);
    this.isInitialized = true;
    return true;
  }

  async initializeForGrid(startIndex = 0) {
    const cacheDefinition = this._buildRequestDefinition();
    const cached = photoSetCache.get(cacheDefinition);

    if (cached) {
      this.sessionId = cached.session.id;
      this.totalCount = cached.session.totalCount;
      this.currentIndex = startIndex;
      this.window.setRange(0, cached.photos);
      this.isInitialized = true;

      this.emit('cacheLoaded', {
        photoCount: cached.photos.length,
        totalCount: this.totalCount,
        age: Date.now() - cached.timestamp
      });

      this._refreshInBackground(cacheDefinition, cached).catch(error => {
        console.error('[PhotoSet] Background refresh failed:', error);
      });

      return true;
    }

    const response = await this.loadWindow(startIndex);
    this.totalCount = response.totalCount;
    this.currentIndex = startIndex;
    this.isInitialized = true;

    photoSetCache.set(
      cacheDefinition,
      { id: this.sessionId, totalCount: this.totalCount },
      response.photos
    );

    return true;
  }

  async _refreshInBackground(cacheDefinition, cached) {
    this.emit('refreshStart', {});

    try {
      this.sessionId = null;
      const response = await this.loadWindow(0, 200);
      this.sessionId = response.sessionId;

      const changes = this._detectChanges(cached.photos, response.photos);
      if (changes.hasChanges) {
        photoSetCache.set(
          cacheDefinition,
          { id: this.sessionId, totalCount: response.totalCount },
          response.photos
        );
        this.window.setRange(0, response.photos);
        this.totalCount = response.totalCount;

        this.emit('refreshComplete', {
          changes,
          newTotal: response.totalCount,
          oldTotal: cached.session.totalCount
        });
      } else {
        this.emit('refreshComplete', { changes: null });
      }
    } catch (error) {
      console.error('[PhotoSet] Background refresh error:', error);
      this.emit('refreshError', { error: error.message });
    }
  }

  _detectChanges(cachedPhotos, freshPhotos) {
    const changes = {
      hasChanges: false,
      added: 0,
      removed: 0,
      modified: 0,
      newPhotoIds: []
    };

    if (cachedPhotos.length !== freshPhotos.length) {
      changes.hasChanges = true;
      changes.added = Math.max(0, freshPhotos.length - cachedPhotos.length);
      changes.removed = Math.max(0, cachedPhotos.length - freshPhotos.length);
    }

    const cachedIds = new Set(cachedPhotos.map(p => p.id));
    for (const photo of freshPhotos) {
      if (!cachedIds.has(photo.id)) {
        changes.hasChanges = true;
        changes.newPhotoIds.push(photo.id);
      }
    }

    const checkCount = Math.min(10, cachedPhotos.length, freshPhotos.length);
    for (let i = 0; i < checkCount; i++) {
      if (cachedPhotos[i].id === freshPhotos[i].id &&
          this._photoMetadataChanged(cachedPhotos[i], freshPhotos[i])) {
        changes.hasChanges = true;
        changes.modified++;
      }
    }

    return changes;
  }

  _photoMetadataChanged(cached, fresh) {
    const cachedName = cached.fileName || cached.originalFileName;
    const freshName = fresh.fileName || fresh.originalFileName;
    return cached.isFavorite !== fresh.isFavorite ||
           cached.rating !== fresh.rating ||
           cachedName !== freshName;
  }

  async next() {
    if (!this.canGoNext) return false;

    try {
      this.currentIndex++;
      await this.loadPhotoAtIndex(this.currentIndex);
      this.preloader.recordNavigation(this.currentIndex);
      this.emit('navigate', {
        index: this.currentIndex,
        photo: this.currentPhoto,
        direction: 'next'
      });
      return true;
    } catch (error) {
      this.currentIndex--;
      throw error;
    }
  }

  async previous() {
    if (!this.canGoPrevious) return false;

    try {
      this.currentIndex--;
      await this.loadPhotoAtIndex(this.currentIndex);
      this.preloader.recordNavigation(this.currentIndex);
      this.emit('navigate', {
        index: this.currentIndex,
        photo: this.currentPhoto,
        direction: 'previous'
      });
      return true;
    } catch (error) {
      this.currentIndex++;
      throw error;
    }
  }

  async loadPhotoAtIndex(index) {
    if (this.window.needsSlide(index)) {
      await this.slideWindow(index);
    }

    let photo = this.window.get(index);
    if (!photo) {
      photo = await this.fetchPhotoAtIndex(index);
      this.window.set(index, photo);
    }

    this.currentPhoto = photo;
    await this.preloader.preload(this, this.currentIndex);
    return photo;
  }

  async slideWindow(targetIndex) {
    const newRange = this.window.calculateNewRange(targetIndex, this.totalCount);
    const missingRanges = this.window.slide(newRange.start, newRange.end);

    for (const range of missingRanges) {
      await this.loadWindow(range.start, range.end - range.start);
    }
  }

  async loadWindow(startIndex, count = null) {
    if (count === null) {
      const range = this.window.calculateNewRange(startIndex, this.totalCount);
      startIndex = range.start;
      count = range.end - range.start;
    }

    const request = {
      startIndex,
      count: count || 200
    };

    if (this.sessionId) {
      request.sessionId = this.sessionId;
    } else {
      request.definition = this._buildRequestDefinition();
    }

    const response = await this.api.post('/api/photosets/query', request);
    if (response.sessionId) {
      this.sessionId = response.sessionId;
    }

    this.window.setRange(response.startIndex, response.photos);
    return response;
  }

  async getPhotoIndex(photoId) {
    return this.api.get(`/api/photos/${photoId}/index`, {
      context: this.definition.type,
      collectionId: this.definition.id,
      eventId: this.definition.eventId,
      searchQuery: this.definition.searchQuery,
      searchAlpha: this.definition.searchAlpha,
      sortBy: this.definition.sortBy || 'capturedAt',
      sortOrder: this.definition.sortOrder || 'desc',
      filters: this.definition.filters ? JSON.stringify(this.definition.filters) : undefined
    });
  }

  async fetchPhotoAtIndex(index) {
    const request = {
      startIndex: index,
      count: 1
    };

    if (this.sessionId) {
      request.sessionId = this.sessionId;
    } else {
      request.definition = this._buildRequestDefinition();
    }

    const response = await this.api.post('/api/photosets/query', request);
    if (response.sessionId && !this.sessionId) {
      this.sessionId = response.sessionId;
    }

    return response.photos[0];
  }

  getCurrentPhoto() {
    return this.currentPhoto;
  }

  getPhotosInWindow() {
    const indices = Array.from(this.window.cache.keys()).sort((a, b) => a - b);
    return indices.map(index => this.window.cache.get(index));
  }

  clear() {
    this.window.clear();
    this.preloader.clear();
    this.sessionId = null;
    this.currentIndex = -1;
    this.currentPhoto = null;
    this.isInitialized = false;
  }

  static invalidateCache(context, photoId = null) {
    if (photoId) {
      photoSetCache.invalidatePhoto(photoId);
    } else if (context) {
      photoSetCache.invalidateContext(context);
    } else {
      photoSetCache.invalidateAll();
    }
  }

  get canGoNext() {
    return this.currentIndex < this.totalCount - 1;
  }

  get canGoPrevious() {
    return this.currentIndex > 0;
  }

  on(event, handler) {
    if (!this.listeners.has(event)) {
      this.listeners.set(event, []);
    }
    this.listeners.get(event).push(handler);
  }

  emit(event, data) {
    if (this.listeners.has(event)) {
      this.listeners.get(event).forEach(handler => {
        try {
          handler(data);
        } catch (error) {
          console.error(`[PhotoSet] Event handler error for '${event}':`, error);
        }
      });
    }
  }
}
