// ═══════════════════════════════════════════════════════════════════════════
// BlendToFBX — Renderer (Frontend Logic)
// ═══════════════════════════════════════════════════════════════════════════

document.addEventListener('DOMContentLoaded', () => {
  // ─── Element References ────────────────────────────────────────────────
  const dropZone = document.getElementById('dropZone');
  const fileInput = document.getElementById('fileInput');
  const queueList = document.getElementById('queueList');
  const btnConvert = document.getElementById('btn-convert');
  const btnCancel = document.getElementById('btn-cancel');
  const btnClearQueue = document.getElementById('btn-clear-queue');
  const btnClearLog = document.getElementById('btn-clear-log');
  const btnBrowseOutput = document.getElementById('btn-browse-output');
  const btnBrowseBlender = document.getElementById('btn-browse-blender');
  const btnOpenFolder = document.getElementById('btn-open-folder');
  const btnSettings = document.getElementById('btn-settings');
  const settingsToggle = document.getElementById('settingsToggle');
  const settingsCard = document.getElementById('settingsCard');
  const outputDirInput = document.getElementById('outputDir');
  const textureResSelect = document.getElementById('textureRes');
  const blenderPathInput = document.getElementById('blenderPathInput');
  const statusDot = document.getElementById('statusDot');
  const statusText = document.getElementById('statusText');
  const progressSection = document.getElementById('progressSection');
  const progressFill = document.getElementById('progressFill');
  const progressLabel = document.getElementById('progressLabel');
  const progressPercent = document.getElementById('progressPercent');
  const logBody = document.getElementById('logBody');
  const resultCard = document.getElementById('resultCard');
  const resultTitle = document.getElementById('resultTitle');
  const resultDetails = document.getElementById('resultDetails');

  // ─── State ─────────────────────────────────────────────────────────────
  let fileQueue = [];
  let isConverting = false;
  let lastOutputDir = null;

  // ─── Global Drag & Drop Prevention ────────────────────────────────────
  // Prevent Electron from navigating to dropped files
  document.addEventListener('dragover', (e) => {
    e.preventDefault();
    e.stopPropagation();
  });
  document.addEventListener('drop', (e) => {
    e.preventDefault();
    e.stopPropagation();
  });

  // ─── Window Controls ──────────────────────────────────────────────────
  document.getElementById('btn-minimize').addEventListener('click', () => window.api.minimize());
  document.getElementById('btn-maximize').addEventListener('click', () => window.api.maximize());
  document.getElementById('btn-close').addEventListener('click', () => window.api.close());

  // ─── Initialize ────────────────────────────────────────────────────────
  async function init() {
    const blenderPath = await window.api.getBlenderPath();
    if (blenderPath) {
      blenderPathInput.value = blenderPath;
      statusDot.classList.add('active');
      statusText.textContent = `Blender found: ${getFileName(blenderPath)}`;
    } else {
      statusDot.classList.add('error');
      statusText.textContent = 'Blender not found — click ⚙ to set path';
    }
  }

  init();

  // ─── Settings Toggle ──────────────────────────────────────────────────
  settingsToggle.addEventListener('click', () => {
    settingsCard.classList.toggle('collapsed');
  });

  btnSettings.addEventListener('click', () => {
    settingsCard.classList.remove('collapsed');
    settingsCard.scrollIntoView({ behavior: 'smooth' });
  });

  // ─── Format Selector Logic ────────────────────────────────────────────
  const formatRadios = document.querySelectorAll('input[name="format"]');
  const dropBadge = document.getElementById('dropBadge');
  const btnConvertText = btnConvert.querySelector('.btn-convert-text');

  formatRadios.forEach(radio => {
    radio.addEventListener('change', (e) => {
      // Update selected class
      document.querySelectorAll('.format-option').forEach(opt => {
        opt.classList.remove('selected');
      });
      e.target.closest('.format-option').classList.add('selected');

      const format = e.target.value.toUpperCase();
      // Update UI elements based on format
      dropBadge.textContent = `.blend → .${format.toLowerCase()}`;
      btnConvertText.textContent = `Convert to ${format}`;
    });
  });

  // ─── Drop Zone ─────────────────────────────────────────────────────────

  // Click to browse — use Electron's native dialog (not HTML file input)
  dropZone.addEventListener('click', async () => {
    if (isConverting) return;
    const filePaths = await window.api.browseBlendFiles();
    if (filePaths && filePaths.length > 0) {
      addFilesFromPaths(filePaths);
    }
  });

  // Drag over
  dropZone.addEventListener('dragover', (e) => {
    e.preventDefault();
    e.stopPropagation();
    dropZone.classList.add('drag-over');
  });

  dropZone.addEventListener('dragleave', (e) => {
    e.preventDefault();
    e.stopPropagation();
    dropZone.classList.remove('drag-over');
  });

  // Drop — use webUtils.getPathForFile via preload bridge
  dropZone.addEventListener('drop', (e) => {
    e.preventDefault();
    e.stopPropagation();
    dropZone.classList.remove('drag-over');

    const droppedFiles = Array.from(e.dataTransfer.files);
    const blendFiles = [];

    for (const file of droppedFiles) {
      if (!file.name.toLowerCase().endsWith('.blend')) continue;

      // Use Electron's webUtils to get the real filesystem path
      let filePath;
      try {
        filePath = window.api.getFilePath(file);
      } catch (err) {
        // Fallback to file.path (older Electron) or skip
        filePath = file.path;
      }

      if (filePath) {
        blendFiles.push({ name: file.name, path: filePath });
      } else {
        console.warn('Could not get path for file:', file.name);
      }
    }

    if (blendFiles.length === 0) {
      appendLog('⚠ No .blend files found in drop.\n');
      return;
    }

    addFilesFromObjects(blendFiles);
  });

  // Keep the file input as a hidden fallback (not used directly now)
  fileInput.addEventListener('change', (e) => {
    const files = Array.from(e.target.files);
    const blendFiles = [];
    for (const file of files) {
      let filePath;
      try {
        filePath = window.api.getFilePath(file);
      } catch (err) {
        filePath = file.path;
      }
      if (filePath) {
        blendFiles.push({ name: file.name, path: filePath });
      }
    }
    if (blendFiles.length > 0) addFilesFromObjects(blendFiles);
    fileInput.value = '';
  });

  // ─── File Queue Management ────────────────────────────────────────────

  // Add files from native dialog (array of path strings)
  function addFilesFromPaths(filePaths) {
    for (const filePath of filePaths) {
      if (fileQueue.some(f => f.path === filePath)) continue;
      const name = filePath.split(/[/\\]/).pop() || filePath;
      fileQueue.push({
        name: name,
        path: filePath,
        status: 'pending',
        id: Date.now() + Math.random(),
      });
    }
    renderQueue();
    updateConvertButton();
  }

  // Add files from objects with { name, path }
  function addFilesFromObjects(files) {
    for (const file of files) {
      if (fileQueue.some(f => f.path === file.path)) continue;
      fileQueue.push({
        name: file.name,
        path: file.path,
        status: 'pending',
        id: Date.now() + Math.random(),
      });
    }
    renderQueue();
    updateConvertButton();
  }

  function removeFile(id) {
    fileQueue = fileQueue.filter(f => f.id !== id);
    renderQueue();
    updateConvertButton();
  }

  function clearQueue() {
    fileQueue = fileQueue.filter(f => f.status === 'converting');
    renderQueue();
    updateConvertButton();
  }

  function renderQueue() {
    if (fileQueue.length === 0) {
      queueList.innerHTML = '<div class="queue-empty"><span>No files in queue</span></div>';
      return;
    }

    queueList.innerHTML = fileQueue.map(f => `
      <div class="queue-item" data-id="${f.id}">
        <div class="queue-item-icon">
          <svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2">
            <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/>
            <path d="M14 2v6h6"/>
          </svg>
        </div>
        <div class="queue-item-info">
          <div class="queue-item-name">${escapeHtml(f.name)}</div>
          <div class="queue-item-path" title="${escapeHtml(f.path || '')}">${escapeHtml(getDirName(f.path))}</div>
        </div>
        <span class="queue-item-status ${f.status}">${getStatusLabel(f.status)}</span>
        ${f.status !== 'converting' ? `
          <button class="queue-item-remove" data-remove="${f.id}" title="Remove">
            <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M18 6L6 18M6 6l12 12"/></svg>
          </button>
        ` : ''}
      </div>
    `).join('');

    // Bind remove buttons
    queueList.querySelectorAll('[data-remove]').forEach(btn => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        removeFile(parseFloat(btn.dataset.remove));
      });
    });
  }

  function updateConvertButton() {
    const hasPending = fileQueue.some(f => f.status === 'pending');
    btnConvert.disabled = !hasPending || isConverting;
  }

  function getStatusLabel(status) {
    const labels = { pending: 'Pending', converting: 'Converting...', done: 'Done', error: 'Failed' };
    return labels[status] || status;
  }

  btnClearQueue.addEventListener('click', clearQueue);

  // ─── Browse Buttons ───────────────────────────────────────────────────
  btnBrowseOutput.addEventListener('click', async () => {
    const dir = await window.api.browseOutput();
    if (dir) outputDirInput.value = dir;
  });

  btnBrowseBlender.addEventListener('click', async () => {
    const path = await window.api.browseBlender();
    if (path) {
      blenderPathInput.value = path;
      statusDot.className = 'status-dot active';
      statusText.textContent = `Blender: ${getFileName(path)}`;
    }
  });

  // ─── Log ───────────────────────────────────────────────────────────────
  function appendLog(text) {
    // Remove welcome message on first log
    const welcome = logBody.querySelector('.log-welcome');
    if (welcome) welcome.remove();

    const span = document.createElement('span');
    // Color code certain lines
    if (text.includes('✓') || text.includes('Complete')) {
      span.style.color = '#22c55e';
    } else if (text.includes('✗') || text.includes('Error') || text.includes('ERROR')) {
      span.style.color = '#ef4444';
    } else if (text.includes('[stderr]')) {
      span.style.color = '#eab308';
    } else if (text.startsWith('>')) {
      span.style.color = '#55556a';
    }
    span.textContent = text;
    logBody.appendChild(span);
    logBody.scrollTop = logBody.scrollHeight;
  }

  function clearLog() {
    logBody.innerHTML = '<div class="log-welcome"><span class="log-welcome-icon">⚡</span><span>Ready. Drop a .blend file to begin.</span></div>';
  }

  btnClearLog.addEventListener('click', clearLog);

  // ─── Conversion Progress Events ───────────────────────────────────────
  window.api.onConversionProgress((percent) => {
    progressFill.style.width = `${percent}%`;
    progressPercent.textContent = `${percent}%`;
  });

  window.api.onConversionLog((message) => {
    appendLog(message);
  });

  // ─── Convert ──────────────────────────────────────────────────────────
  btnConvert.addEventListener('click', startConversion);

  async function startConversion() {
    const pendingFiles = fileQueue.filter(f => f.status === 'pending');
    if (pendingFiles.length === 0) return;

    isConverting = true;
    btnConvert.style.display = 'none';
    btnCancel.style.display = 'flex';
    progressSection.style.display = 'block';
    resultCard.style.display = 'none';
    dropZone.classList.add('converting');
    updateConvertButton();

    const outputDir = outputDirInput.value || '';
    const textureRes = parseInt(textureResSelect.value);
    const format = document.querySelector('input[name="format"]:checked').value;
    let successCount = 0;
    let errorCount = 0;

    for (const file of pendingFiles) {
      file.status = 'converting';
      renderQueue();
      progressFill.style.width = '0%';
      progressPercent.textContent = '0%';
      progressLabel.textContent = `Converting ${file.name}...`;

      appendLog(`\n━━━ Converting: ${file.name} ━━━\n`);

      try {
        const result = await window.api.convert({
          inputFile: file.path,
          outputDir: outputDir || undefined,
          textureResolution: textureRes,
          format: format,
        });

        if (result.success) {
          file.status = 'done';
          successCount++;
          lastOutputDir = result.outputDir;
          appendLog(`✓ ${file.name} → ${result.fileSize} MB\n`);
        } else {
          file.status = 'error';
          errorCount++;
          appendLog(`✗ ${file.name}: ${result.error}\n`);
        }
      } catch (err) {
        file.status = 'error';
        errorCount++;
        appendLog(`✗ ${file.name}: ${err.message}\n`);
      }

      renderQueue();
    }

    // Conversion finished
    isConverting = false;
    btnConvert.style.display = 'flex';
    btnCancel.style.display = 'none';
    dropZone.classList.remove('converting');
    updateConvertButton();

    progressFill.style.width = '100%';
    progressPercent.textContent = '100%';
    progressLabel.textContent = 'Conversion complete';

    // Show result card
    resultCard.style.display = 'flex';
    if (errorCount === 0) {
      resultCard.style.borderColor = 'rgba(34, 197, 94, 0.2)';
      resultTitle.textContent = 'All conversions completed!';
      resultDetails.textContent = `${successCount} file${successCount > 1 ? 's' : ''} converted successfully`;
      resultCard.querySelector('.result-icon').className = 'result-icon success';
    } else {
      resultCard.style.borderColor = 'rgba(234, 179, 8, 0.2)';
      resultTitle.textContent = 'Conversion finished with errors';
      resultDetails.textContent = `${successCount} succeeded, ${errorCount} failed`;
      resultCard.querySelector('.result-icon').className = 'result-icon error';
    }
  }

  // ─── Cancel ────────────────────────────────────────────────────────────
  btnCancel.addEventListener('click', async () => {
    await window.api.cancelConversion();
    appendLog('\n⚠ Conversion cancelled by user.\n');
    isConverting = false;
    btnConvert.style.display = 'flex';
    btnCancel.style.display = 'none';
    dropZone.classList.remove('converting');
    progressSection.style.display = 'none';

    // Mark converting files as error
    fileQueue.forEach(f => {
      if (f.status === 'converting') f.status = 'error';
    });
    renderQueue();
    updateConvertButton();
  });

  // ─── Open Output Folder ───────────────────────────────────────────────
  btnOpenFolder.addEventListener('click', () => {
    if (lastOutputDir) window.api.openFolder(lastOutputDir);
  });

  // ─── Helpers ───────────────────────────────────────────────────────────
  function getFileName(filePath) {
    if (!filePath) return '';
    return filePath.split(/[/\\]/).pop();
  }

  function getDirName(filePath) {
    if (!filePath) return '';
    const parts = filePath.split(/[/\\]/);
    parts.pop();
    return parts.join('\\');
  }

  function escapeHtml(text) {
    if (!text) return '';
    const div = document.createElement('div');
    div.textContent = text;
    return div.innerHTML;
  }
});
