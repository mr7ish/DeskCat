"use strict";

const wallpapers = [
  { name: "晨雾", file: "01-morning-mist.jpg", alt: "层层青绿色山脊与晨光" },
  { name: "暮色", file: "02-dusk-dunes.jpg", alt: "粉紫色暮光中的沙丘" },
  { name: "午夜", file: "03-midnight-ridges.jpg", alt: "深蓝山脊上空的一轮明月" },
];
let currentWallpaper = 0;
const galleryButtons = document.querySelectorAll("[data-wall]");

function selectWallpaper(index) {
  currentWallpaper = (index + wallpapers.length) % wallpapers.length;
  const wallpaper = wallpapers[currentWallpaper];
  const image = document.querySelector("#hero-image");
  image.src = "assets/" + wallpaper.file;
  image.alt = wallpaper.alt;
  document.querySelector("#hero-caption").textContent = wallpaper.name + " · 内置壁纸";
  document.querySelector("#gallery-status").textContent = "首页桌面预览已选用「" + wallpaper.name + "」。";
  galleryButtons.forEach((button, position) => {
    button.setAttribute("aria-pressed", String(position === currentWallpaper));
  });
}

document.querySelectorAll("[data-step]").forEach(button => {
  button.addEventListener("click", () => selectWallpaper(currentWallpaper + Number(button.dataset.step)));
});
galleryButtons.forEach(button => {
  button.addEventListener("click", () => selectWallpaper(Number(button.dataset.wall)));
});

const groups = {
  work: {
    title: "日常办公",
    entries: [["browser", "浏览器"], ["notes", "记事本"], ["terminal", "终端"]],
  },
  creative: {
    title: "创作工具",
    entries: [["photo", "照片"], ["paint", "画图"], ["music", "音乐"]],
  },
};
const groupButtons = document.querySelectorAll("[data-group]");
const demoDock = document.querySelector("#demo-dock");
const demoContent = document.querySelector("#demo-content");
const openApps = new Set(["浏览器"]);

function showPanel(title, description) {
  const heading = document.createElement("h4");
  heading.textContent = title;
  const text = document.createElement("p");
  text.textContent = description;
  demoContent.replaceChildren(heading, text);
}

function dockButton(icon, label, action) {
  const button = document.createElement("button");
  button.type = "button";
  button.title = label;
  button.setAttribute("aria-label", label);
  button.append(icon);
  button.addEventListener("click", action);
  return button;
}

function tile(type) {
  const icon = document.createElement("i");
  icon.className = "tile " + type;
  icon.setAttribute("aria-hidden", "true");
  return icon;
}

function showCollection() {
  showPanel("收纳箱", "示例快捷方式");
  const list = document.createElement("ul");
  for (const label of ["项目资料", "会议笔记.txt"]) {
    const item = document.createElement("li");
    item.textContent = label;
    list.append(item);
  }
  demoContent.append(list);
}

function selectGroup(key) {
  const group = groups[key];
  groupButtons.forEach(button => button.setAttribute("aria-pressed", String(button.dataset.group === key)));
  const home = new Image();
  home.src = "assets/deskcat.png";
  home.alt = "";
  demoDock.replaceChildren(dockButton(home, "DeskCat 主窗口", () => {
    showPanel("DeskCat 主窗口", "在应用中，点击这个固定入口即可打开壁纸、Dock 和桌面设置。");
  }));
  for (const [type, label] of group.entries) {
    demoDock.append(dockButton(tile(type), label, () => {
      const wasOpen = openApps.has(label);
      openApps.add(label);
      showPanel(label, wasOpen ? "已切回示例中最近使用的窗口。" : "已打开示例窗口。再次点击这个图标，可直接切回。");
    }));
  }
  demoDock.append(dockButton(tile("folder"), "收纳箱", showCollection));
  showPanel(group.title, group.entries.map(entry => entry[1]).join("、") + "已固定在这个示例分组。");
}

groupButtons.forEach(button => button.addEventListener("click", () => selectGroup(button.dataset.group)));
selectGroup("work");
