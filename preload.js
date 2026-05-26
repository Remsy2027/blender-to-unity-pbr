const { contextBridge, ipcRenderer, webUtils } = require('electron');

contextBridge.exposeInMainWorld('api', {
  // Window controls
  minimize: () => ipcRenderer.send('window-minimize'),
  maximize: () => ipcRenderer.send('window-maximize'),
  close: () => ipcRenderer.send('window-close'),

  // Blender
  getBlenderPath: () => ipcRenderer.invoke('get-blender-path'),
  detectBlender: () => ipcRenderer.invoke('detect-blender'),
  browseBlender: () => ipcRenderer.invoke('browse-blender'),
  setBlenderPath: (p) => ipcRenderer.invoke('set-blender-path', p),

  // File operations
  browseOutput: () => ipcRenderer.invoke('browse-output'),
  browseBlendFiles: () => ipcRenderer.invoke('browse-blend-files'),
  openFolder: (p) => ipcRenderer.invoke('open-folder', p),

  // Get the real filesystem path from a dropped File object
  getFilePath: (file) => webUtils.getPathForFile(file),

  // Conversion
  convert: (options) => ipcRenderer.invoke('convert', options),
  cancelConversion: () => ipcRenderer.invoke('cancel-conversion'),

  // Events from main
  onConversionProgress: (callback) => {
    ipcRenderer.on('conversion-progress', (_, progress) => callback(progress));
  },
  onConversionLog: (callback) => {
    ipcRenderer.on('conversion-log', (_, message) => callback(message));
  },

  // App info
  getVersion: () => ipcRenderer.invoke('get-version'),
});
