# Web Player VSR Icon Injection

The Jellyfin web player (jellyfin-web) needs to inject the VSR icon into the video container. Add the following code to `src/components/videoplayer/videoplayer.js` or equivalent in jellyfin-web.

## Icon HTML
```html
<div id="rtx-vsr-icon" class="rtx-vsr-icon" style="display: none;">
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8zm.5-13H11v6l5.2 3.2.8-1.3-4.5-2.7V7z" fill="currentColor"/>
    </svg>
    <span class="rtx-vsr-tooltip">NVIDIA RTX VSR</span>
</div>
```

## CSS (add to `styles/videoplayer.css` or global CSS)
```css
.rtx-vsr-icon {
    position: absolute;
    right: 16px;
    top: 50%;
    transform: translateY(-50%);
    cursor: pointer;
    z-index: 1000;
    opacity: 0.8;
    transition: opacity 0.2s;
}
.rtx-vsr-icon:hover {
    opacity: 1;
}
.rtx-vsr-icon svg {
    color: var(--primary-color, #0096d6);
}
.rtx-vsr-icon.disabled svg {
    color: var(--text-muted, #6c757d);
}
.rtx-vsr-tooltip {
    position: absolute;
    bottom: -30px;
    left: 50%;
    transform: translateX(-50%);
    background: rgba(0,0,0,0.8);
    color: white;
    padding: 4px 8px;
    border-radius: 4px;
    font-size: 11px;
    white-space: nowrap;
    opacity: 0;
    transition: opacity 0.2s;
    pointer-events: none;
}
.rtx-vsr-icon:hover .rtx-vsr-tooltip {
    opacity: 1;
}
```

## JavaScript Injection (add after video player initialization)
```javascript
// Inject VSR icon after player ready
if (typeof Player !== 'undefined' && Player.VideoPlayer) {
    const VideoPlayer = Player.VideoPlayer;
    const originalInit = VideoPlayer.prototype.init;
    VideoPlayer.prototype.init = function() {
        originalInit.call(this);
        // Wait for video element to be ready
        setTimeout(() => {
            this.on('ready', () => {
                this.injectVsrIcon();
            });
        }, 500);
    };
}

VideoPlayer.prototype.injectVsrIcon = function() {
    const videoContainer = this.el; // or this.container
    const icon = document.getElementById('rtx-vsr-icon');
    if (!icon) {
        const iconHtml = document.createElement('div');
        iconHtml.id = 'rtx-vsr-icon';
        iconHtml.className = 'rtx-vsr-icon';
        iconHtml.innerHTML = `<svg width="24" height="24" viewBox="0 0 24 24" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8zm.5-13H11v6l5.2 3.2.8-1.3-4.5-2.7V7z" fill="currentColor"/></svg><span class="rtx-vsr-tooltip">NVIDIA RTX VSR</span>`;
        videoContainer.appendChild(iconHtml);
    }
    // Update icon state based on API call
    this.updateVsrIconState();
};

VideoPlayer.prototype.updateVsrIconState = async function() {
    try {
        const response = await fetch('/Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/FilterStatus');
        const data = await response.json();
        const icon = document.getElementById('rtx-vsr-icon');
        if (icon) {
            icon.classList.toggle('disabled', !data.filterAvailable);
            icon.style.display = data.filterAvailable && currentConfig.ShowWebPlayerIcon ? 'block' : 'none';
        }
    } catch (e) {
        console.error('Failed to update VSR icon:', e);
    }
};

// Listen for API toggle events (optional)
window.addEventListener('message', (e) => {
    if (e.data.type === 'VSR_TOGGLE') {
        setTimeout(() => {
            if (typeof Player !== 'undefined' && Player.VideoPlayer) {
                Player.VideoPlayer.instances.forEach(player => {
                    player.updateVsrIconState();
                });
            }
        }, 100);
    }
});
```

## Popup Integration
Add a click handler to the icon:
```javascript
document.getElementById('rtx-vsr-icon').addEventListener('click', async () => {
    const response = await fetch('/Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/VsrStatus');
    const data = await response.json();
    // Show modal with data.nativeResolution, data.clientResolution, data.vsrResolution
    // Include "Toggle VSR" button that calls POST /ToggleVsr
});
```

## Build Instructions
- Add SVG file to `assets/images/icon-rtx-vsr.svg`
- Update `webpack.config.js` to include the new icon in the assets bundle
- Rebuild jellyfin-web with `npm run build`
- Deploy the updated web player to Jellyfin server
