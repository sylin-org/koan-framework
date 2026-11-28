/**
 * Lightbox Announcement Manager
 * Manages screen reader announcements for accessibility
 */

export class AnnouncementManager {
  constructor() {
    this.liveRegion = this.createLiveRegion();
  }

  createLiveRegion() {
    const region = document.createElement('div');
    region.className = 'sr-only';
    region.setAttribute('aria-live', 'polite');
    region.setAttribute('aria-atomic', 'true');
    document.body.appendChild(region);
    return region;
  }

  announce(message, priority = 'polite') {
    if (!message) return;

    // Change priority to assertive for errors
    this.liveRegion.setAttribute('aria-live', priority);

    // Clear and set message (timeout ensures screen readers pick up the change)
    this.liveRegion.textContent = '';
    setTimeout(() => {
      this.liveRegion.textContent = message;
    }, 100);
  }

  announcePhotoChange(index, total, filename) {
    this.announce(`Photo ${index + 1} of ${total}. ${filename}`);
  }

  announcePanelState(isOpen) {
    this.announce(isOpen ? 'Photo information panel opened' : 'Photo information panel closed');
  }

  destroy() {
    if (this.liveRegion && this.liveRegion.parentNode) {
      this.liveRegion.parentNode.removeChild(this.liveRegion);
    }
  }
}
