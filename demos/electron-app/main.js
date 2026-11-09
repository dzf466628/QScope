// QScope Electron demo 主进程：加载本地渲染页面（QScope 识别的就是这个入口）
const { app, BrowserWindow } = require('electron');

function createWindow() {
  const win = new BrowserWindow({
    width: 900,
    height: 620,
    title: 'QScope Electron Demo',
  });
  win.loadFile('index.html');
}

app.whenReady().then(createWindow);
app.on('window-all-closed', () => app.quit());
