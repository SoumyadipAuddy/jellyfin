# Web Player UI Implementation for RTX VSR Icon and Popup

## Overview
The native Jellyfin web player (jellyfin-web) should display a VSR toggle icon beside the subtitles area. Clicking the icon shows a popup with three resolution values and a quick toggle button.

## Icon Placement
- Position: Lower right of the video container, adjacent to the subtitles area
- Icon: SVG icon representing NVIDIA RTX VSR (e.g., `icon-rtx-vsr.svg`)
- State: Filled/colored when VSR is enabled, outline when disabled
- Tooltip: "NVIDIA RTX VSR: ON/OFF"

## Popup Content
When clicked, show a modal with:

| Field | Value Source | Description |
|-------|--------------|-------------|
| **Native Resolution** | Video stream metadata (`videoWidth`/`videoHeight` from HTML5 video element) | The actual resolution of the video file |
| **Client Requested** | `player.getPresentationSize()` or stream metadata | Resolution the player is currently using (may be lower due to bandwidth) |
| **VSR Output** | Same as Native (VSR doesn't change resolution) | Resolution after VSR processing |

## Quick Toggle
- Button: "Toggle VSR" (primary action)
- Behavior: Calls `POST /Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/ToggleVsr`
- Feedback: Show loading state, then update icon state and close popup

## API Integration
The web player JavaScript should:

1. **Fetch VSR Status** on load:
   ```javascript
   fetch('/Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/FilterStatus')
     .then(r => r.json())
     .then(data => {
       // Update icon state
       // Show/hide icon based on data.filterAvailable
     })
   ```

2. **Toggle VSR**:
   ```javascript
   fetch('/Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/ToggleVsr', { method: 'POST' })
     .then(r => r.json())
     .then(data => {
       // Update UI, fetch new status
     })
   ```

3. **Get Detailed Status** for popup:
   ```javascript
   fetch('/Plugins/Jellyfin.Plugin.RtxVideoSuperResolution/VsrStatus')
     .then(r => r.json())
     .then(data => {
       // Populate popup fields
     })
   ```

## Implementation Notes
- The icon should be injected into the video container after the player initializes
- Use CSS custom properties to sync icon state with API response
- The popup should be accessible via keyboard navigation
- Ensure the icon doesn't interfere with existing subtitle controls
- Test on both desktop and mobile views

## Dependencies
- The web player must be rebuilt with the new icon SVG (add to `assets/images/`) and updated CSS
- The plugin's `config.html` can include a toggle for "Show VSR icon in web player" if desired
