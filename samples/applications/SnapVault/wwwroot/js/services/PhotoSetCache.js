/**
 * PhotoSetCache - Client-side caching for photoset results
 * Provides instant loading by showing cached data while refreshing in background
 */

export class PhotoSetCache {
  constructor() {
    this.CACHE_PREFIX = 'photoset_cache:';
    this.CACHE_TTL = 24 * 60 * 60 * 1000; // 1 day
    this.MAX_ENTRIES = 10; // LRU eviction
  }

  _getCacheKey(definition) {
    const parts = [
      definition.context,
      definition.sortBy || 'capturedAt',
      definition.sortOrder || 'desc'
    ];

    if (definition.context === 'collection' && definition.collectionId) {
      parts.push(definition.collectionId);
    }

    if (definition.context === 'event' && definition.eventId) {
      parts.push(definition.eventId);
    }

    if (definition.context === 'search' && definition.searchQuery) {
      parts.push(definition.searchQuery);
      parts.push(String(definition.searchAlpha ?? 0.5));
    }

    return this.CACHE_PREFIX + parts.join(':');
  }

  get(definition) {
    const key = this._getCacheKey(definition);

    try {
      const cached = localStorage.getItem(key);
      if (!cached) return null;

      const data = JSON.parse(cached);
      if (!data.session || !data.photos || !data.timestamp || !data.version) {
        this.invalidate(definition);
        return null;
      }

      if (Date.now() - data.timestamp > this.CACHE_TTL) {
        this.invalidate(definition);
        return null;
      }

      data.lastAccessed = Date.now();
      localStorage.setItem(key, JSON.stringify(data));
      return data;
    } catch (error) {
      console.error('[PhotoSetCache] Error reading cache:', error);
      this.invalidate(definition);
      return null;
    }
  }

  set(definition, session, photos) {
    const key = this._getCacheKey(definition);
    const data = {
      version: 1,
      timestamp: Date.now(),
      lastAccessed: Date.now(),
      session,
      photos,
      definition
    };

    try {
      localStorage.setItem(key, JSON.stringify(data));
      this._cleanupOldEntries();
    } catch (error) {
      if (error.name === 'QuotaExceededError') {
        this._cleanupOldEntries(true);
        try {
          localStorage.setItem(key, JSON.stringify(data));
        } catch (retryError) {
          console.error('[PhotoSetCache] Failed to cache after cleanup:', retryError);
        }
      } else {
        console.error('[PhotoSetCache] Error writing cache:', error);
      }
    }
  }

  invalidate(definition) {
    localStorage.removeItem(this._getCacheKey(definition));
  }

  invalidateContext(context) {
    for (const key of this._getAllCacheKeys()) {
      if (key.includes(`:${context}:`)) {
        localStorage.removeItem(key);
      }
    }
  }

  invalidatePhoto(photoId) {
    for (const key of this._getAllCacheKeys()) {
      try {
        const cached = localStorage.getItem(key);
        if (!cached) continue;
        const data = JSON.parse(cached);
        if (data.photos && data.photos.some(p => p.id === photoId)) {
          localStorage.removeItem(key);
        }
      } catch (error) {
        console.error('[PhotoSetCache] Error checking cache entry:', error);
      }
    }
  }

  invalidateAll() {
    for (const key of this._getAllCacheKeys()) {
      localStorage.removeItem(key);
    }
  }

  _getAllCacheKeys() {
    const keys = [];
    for (let i = 0; i < localStorage.length; i++) {
      const key = localStorage.key(i);
      if (key && key.startsWith(this.CACHE_PREFIX)) {
        keys.push(key);
      }
    }
    return keys;
  }

  _cleanupOldEntries(aggressive = false) {
    const keys = this._getAllCacheKeys();
    if (keys.length <= this.MAX_ENTRIES && !aggressive) return;

    const entries = [];
    for (const key of keys) {
      try {
        const cached = localStorage.getItem(key);
        if (!cached) continue;
        const data = JSON.parse(cached);
        entries.push({ key, lastAccessed: data.lastAccessed || data.timestamp || 0 });
      } catch {
        localStorage.removeItem(key);
      }
    }

    entries.sort((a, b) => a.lastAccessed - b.lastAccessed);
    const targetCount = aggressive ? Math.floor(this.MAX_ENTRIES / 2) : this.MAX_ENTRIES;
    const toRemove = entries.length - targetCount;

    for (let i = 0; i < toRemove; i++) {
      localStorage.removeItem(entries[i].key);
    }
  }
}

export const photoSetCache = new PhotoSetCache();
