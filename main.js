const { app, BrowserWindow, ipcMain, dialog, shell } = require('electron');
const path = require('path');
const fs = require('fs');
const { spawn } = require('child_process');
const os = require('os');

let mainWindow;
let blenderPath = null;

// ─── Blender Auto-Detection ────────────────────────────────────────────────────

function findBlenderWindows() {
  const { execSync } = require('child_process');
  
  // Common install paths on Windows
  const commonPaths = [];
  const programFiles = [
    process.env['ProgramFiles'],
    process.env['ProgramFiles(x86)'],
    process.env['ProgramW6432'],
  ].filter(Boolean);

  for (const pf of programFiles) {
    const blenderFoundation = path.join(pf, 'Blender Foundation');
    if (fs.existsSync(blenderFoundation)) {
      try {
        const dirs = fs.readdirSync(blenderFoundation);
        for (const dir of dirs.sort().reverse()) {
          const exe = path.join(blenderFoundation, dir, 'blender.exe');
          if (fs.existsSync(exe)) {
            commonPaths.push(exe);
          }
        }
      } catch (e) { /* ignore */ }
    }
  }

  // Also try Steam paths
  const steamPaths = [
    path.join(process.env['ProgramFiles(x86)'] || '', 'Steam', 'steamapps', 'common', 'Blender', 'blender.exe'),
    path.join('C:', 'Program Files', 'Steam', 'steamapps', 'common', 'Blender', 'blender.exe'),
  ];
  for (const sp of steamPaths) {
    if (fs.existsSync(sp)) commonPaths.push(sp);
  }

  // Try Windows Registry
  try {
    const regOutput = execSync(
      'reg query "HKEY_LOCAL_MACHINE\\SOFTWARE\\Classes\\blendfile\\shell\\open\\command" /ve',
      { encoding: 'utf8', timeout: 5000 }
    );
    const match = regOutput.match(/"([^"]+blender\.exe)"/i);
    if (match && fs.existsSync(match[1])) {
      commonPaths.unshift(match[1]);
    }
  } catch (e) { /* registry query failed */ }

  // Try 'where' command
  try {
    const whereOutput = execSync('where blender', { encoding: 'utf8', timeout: 5000 });
    const lines = whereOutput.trim().split('\n');
    for (const line of lines) {
      const p = line.trim();
      if (fs.existsSync(p)) commonPaths.push(p);
    }
  } catch (e) { /* not in PATH */ }

  // Deduplicate
  return [...new Set(commonPaths)];
}

function findBlender() {
  if (process.platform === 'win32') {
    return findBlenderWindows();
  }
  // macOS / Linux fallback
  const paths = ['/usr/bin/blender', '/usr/local/bin/blender', '/snap/bin/blender'];
  if (process.platform === 'darwin') {
    paths.unshift('/Applications/Blender.app/Contents/MacOS/Blender');
  }
  return paths.filter(p => fs.existsSync(p));
}

// ─── Settings Persistence ──────────────────────────────────────────────────────

const settingsPath = path.join(app.getPath('userData'), 'settings.json');

function loadSettings() {
  try {
    if (fs.existsSync(settingsPath)) {
      return JSON.parse(fs.readFileSync(settingsPath, 'utf8'));
    }
  } catch (e) { /* ignore */ }
  return {};
}

function saveSettings(settings) {
  try {
    fs.mkdirSync(path.dirname(settingsPath), { recursive: true });
    fs.writeFileSync(settingsPath, JSON.stringify(settings, null, 2));
  } catch (e) { /* ignore */ }
}

// ─── Window Creation ───────────────────────────────────────────────────────────

function createWindow() {
  mainWindow = new BrowserWindow({
    width: 1100,
    height: 750,
    minWidth: 800,
    minHeight: 600,
    frame: false,
    transparent: false,
    backgroundColor: '#0a0a0f',
    titleBarStyle: 'hidden',
    titleBarOverlay: false,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      nodeIntegration: false,
      contextIsolation: true,
      sandbox: false,
    },
    icon: path.join(__dirname, 'assets', 'icon.png'),
  });

  mainWindow.loadFile('index.html');

  // Open DevTools in dev mode
  if (process.argv.includes('--dev')) {
    mainWindow.webContents.openDevTools();
  }
}

app.whenReady().then(() => {
  createWindow();

  // Auto-detect Blender on startup
  const settings = loadSettings();
  if (settings.blenderPath && fs.existsSync(settings.blenderPath)) {
    blenderPath = settings.blenderPath;
  } else {
    const detected = findBlender();
    if (detected.length > 0) {
      blenderPath = detected[0];
      settings.blenderPath = blenderPath;
      saveSettings(settings);
    }
  }
});

app.on('window-all-closed', () => {
  app.quit();
});

// ─── IPC Handlers ──────────────────────────────────────────────────────────────

// Window controls
ipcMain.on('window-minimize', () => mainWindow?.minimize());
ipcMain.on('window-maximize', () => {
  if (mainWindow?.isMaximized()) mainWindow.unmaximize();
  else mainWindow?.maximize();
});
ipcMain.on('window-close', () => mainWindow?.close());

// Get Blender path
ipcMain.handle('get-blender-path', () => blenderPath);

// Get detected Blender installations
ipcMain.handle('detect-blender', () => {
  const paths = findBlender();
  return paths;
});

// Browse for Blender executable
ipcMain.handle('browse-blender', async () => {
  const result = await dialog.showOpenDialog(mainWindow, {
    title: 'Select Blender Executable',
    filters: [
      { name: 'Blender', extensions: ['exe'] },
      { name: 'All Files', extensions: ['*'] }
    ],
    properties: ['openFile']
  });
  if (!result.canceled && result.filePaths.length > 0) {
    blenderPath = result.filePaths[0];
    const settings = loadSettings();
    settings.blenderPath = blenderPath;
    saveSettings(settings);
    return blenderPath;
  }
  return null;
});

// Set Blender path
ipcMain.handle('set-blender-path', (event, newPath) => {
  if (fs.existsSync(newPath)) {
    blenderPath = newPath;
    const settings = loadSettings();
    settings.blenderPath = newPath;
    saveSettings(settings);
    return true;
  }
  return false;
});

// Browse for output directory
ipcMain.handle('browse-output', async () => {
  const result = await dialog.showOpenDialog(mainWindow, {
    title: 'Select Output Directory',
    properties: ['openDirectory', 'createDirectory']
  });
  if (!result.canceled && result.filePaths.length > 0) {
    return result.filePaths[0];
  }
  return null;
});

// Open folder in explorer
ipcMain.handle('open-folder', async (event, folderPath) => {
  shell.openPath(folderPath);
});

// Browse for .blend files using native dialog
ipcMain.handle('browse-blend-files', async () => {
  const result = await dialog.showOpenDialog(mainWindow, {
    title: 'Select Blender Files',
    filters: [
      { name: 'Blender Files', extensions: ['blend'] },
      { name: 'All Files', extensions: ['*'] }
    ],
    properties: ['openFile', 'multiSelections']
  });
  if (!result.canceled && result.filePaths.length > 0) {
    return result.filePaths;
  }
  return [];
});

// ─── Conversion Logic ──────────────────────────────────────────────────────────

let activeProcess = null;

ipcMain.handle('convert', async (event, options) => {
  const { inputFile, outputDir, textureResolution, format } = options;
  const exportFormat = (format || 'glb').toLowerCase();
  const ext = exportFormat === 'glb' ? '.glb' : '.fbx';

  if (!blenderPath || !fs.existsSync(blenderPath)) {
    return { success: false, error: 'Blender not found. Please set the Blender path in settings.' };
  }

  if (!inputFile || !fs.existsSync(inputFile)) {
    return { success: false, error: `Input file not found: ${inputFile}` };
  }

  // Determine output path
  const baseName = path.basename(inputFile, '.blend');
  const outDir = outputDir || path.dirname(inputFile);
  fs.mkdirSync(outDir, { recursive: true });
  const outputFile = path.join(outDir, `${baseName}${ext}`);

  // Path to our Blender conversion script
  const scriptPath = path.join(__dirname, 'blender_scripts', 'convert.py');
  if (!fs.existsSync(scriptPath)) {
    return { success: false, error: `Conversion script not found: ${scriptPath}` };
  }

  return new Promise((resolve) => {
    const args = [
      '--background',
      inputFile,
      '--python', scriptPath,
      '--',
      outputFile,
      '--resolution', String(textureResolution || 2048),
      '--format', exportFormat,
    ];

    mainWindow?.webContents.send('conversion-log', `> ${blenderPath} ${args.join(' ')}\n`);
    mainWindow?.webContents.send('conversion-progress', 0);

    const proc = spawn(blenderPath, args, {
      cwd: path.dirname(inputFile),
      env: { ...process.env },
    });

    activeProcess = proc;

    let stdout = '';
    let stderr = '';

    proc.stdout.on('data', (data) => {
      const text = data.toString();
      stdout += text;

      // Parse progress messages from our script
      const lines = text.split('\n');
      for (const line of lines) {
        const trimmed = line.trim();

        if (trimmed.startsWith('PROGRESS:')) {
          const parts = trimmed.split(':');
          const percent = parseInt(parts[1]);
          const message = parts.slice(2).join(':');
          mainWindow?.webContents.send('conversion-progress', percent);
          mainWindow?.webContents.send('conversion-log', `[${percent}%] ${message}\n`);
        } else if (trimmed.startsWith('DONE:')) {
          const outPath = trimmed.substring(5);
          mainWindow?.webContents.send('conversion-progress', 100);
          mainWindow?.webContents.send('conversion-log', `✓ Complete: ${outPath}\n`);
        } else if (trimmed.startsWith('ERROR:')) {
          const errMsg = trimmed.substring(6);
          mainWindow?.webContents.send('conversion-log', `✗ Error: ${errMsg}\n`);
        } else if (trimmed.length > 0 && !trimmed.startsWith('Blender') && !trimmed.startsWith('Read ') && !trimmed.startsWith('Info:')) {
          // Filter out Blender's verbose startup messages
          mainWindow?.webContents.send('conversion-log', `${trimmed}\n`);
        }
      }
    });

    proc.stderr.on('data', (data) => {
      const text = data.toString();
      stderr += text;
      // Only show non-trivial stderr
      const lines = text.split('\n').filter(l => l.trim().length > 0);
      for (const line of lines) {
        if (!line.includes('Warning') && !line.includes('ALSA') && !line.includes('libpng')) {
          mainWindow?.webContents.send('conversion-log', `[stderr] ${line.trim()}\n`);
        }
      }
    });

    proc.on('close', (code) => {
      activeProcess = null;

      if (code === 0) {
        // Check if output files exist
        const jsonSidecar = outputFile.replace(ext, '.matdata.json');
        const outputExists = fs.existsSync(outputFile);
        const jsonExists = exportFormat === 'fbx' && fs.existsSync(jsonSidecar);

        if (outputExists) {
          const stats = fs.statSync(outputFile);
          const sizeMB = (stats.size / (1024 * 1024)).toFixed(2);
          mainWindow?.webContents.send('conversion-log', `\nOutput: ${outputFile} (${sizeMB} MB)\n`);
          if (jsonExists) {
            mainWindow?.webContents.send('conversion-log', `Material data: ${jsonSidecar}\n`);
          }
          if (exportFormat === 'glb') {
            mainWindow?.webContents.send('conversion-log', `GLB includes all PBR materials and textures — ready for Unity!\n`);
          }
          resolve({
            success: true,
            outputFile,
            jsonFile: jsonExists ? jsonSidecar : null,
            outputDir: outDir,
            fileSize: sizeMB,
            format: exportFormat,
          });
        } else {
          resolve({
            success: false,
            error: 'Blender process completed but output file was not created.',
          });
        }
      } else {
        resolve({
          success: false,
          error: `Blender exited with code ${code}.\n${stderr.slice(-500)}`,
        });
      }
    });

    proc.on('error', (err) => {
      activeProcess = null;
      resolve({
        success: false,
        error: `Failed to start Blender: ${err.message}`,
      });
    });
  });
});

// Cancel active conversion
ipcMain.handle('cancel-conversion', () => {
  if (activeProcess) {
    activeProcess.kill('SIGTERM');
    activeProcess = null;
    return true;
  }
  return false;
});

// Get app version
ipcMain.handle('get-version', () => app.getVersion());
