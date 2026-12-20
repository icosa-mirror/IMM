import * as THREE from "three";
import type { ImmPlaybackController } from "../runtime/imm-playback";
import type { IMMAsset, IMMViewpointPose, IMMViewpointThumbnail } from "./imm-asset";

export interface IMMControlSource {
    playback: ImmPlaybackController;
    viewpoints: { id: number; name: string }[];
    readonly activeViewpoint: number | undefined;
    getViewpointThumbnails(): Promise<IMMViewpointThumbnail[]>;
    toggle(): void;
    restart(): void;
    selectChapter(index: number): void;
    selectViewpoint(id: number): void;
    seek(seconds: number): void;
}

export function assetControls(asset: IMMAsset, apply: (pose?: IMMViewpointPose) => void): IMMControlSource {
    return {
        playback: asset.playback, viewpoints: asset.viewpoints,
        get activeViewpoint() { return asset.activeViewpoint; },
        getViewpointThumbnails: () => asset.getViewpointThumbnails(),
        toggle() {
            if (asset.waiting) asset.continue();
            else if (asset.playing) asset.pause();
            else asset.play();
        },
        restart: () => apply(asset.restart()),
        selectChapter: index => apply(asset.selectChapter(index)),
        selectViewpoint: id => apply(asset.selectViewpoint(id)),
        seek: seconds => apply(asset.seek(seconds)),
    };
}

interface Button {
    x: number; y: number; w: number; h: number;
    title: string; label: string; action: () => void;
    disabled?: boolean; view?: number; primary?: boolean;
}

const width = 390;
const pageSize = 6;

/** One layout in CSS pixels on desktop and half millimetres in tracking space. */
export function mountIMMControls(source: IMMControlSource, renderer: THREE.WebGLRenderer,
    rig: THREE.Object3D, host: HTMLElement): () => void {
    const { playback: clock, viewpoints } = source;
    const rows = Math.ceil(Math.min(pageSize, viewpoints.length) / 3);
    const pages = Math.ceil(viewpoints.length / pageSize);
    const height = rows * 105 + (pages > 1 ? 46 : 0) + 96;
    const panel = document.createElement("div");
    panel.style.cssText = "position:relative;width:100%;max-width:390px;margin:auto;line-height:0";
    const canvas = document.createElement("canvas");
    canvas.width = width * 2;
    canvas.height = height * 2;
    canvas.style.width = "100%";
    const ctx = canvas.getContext("2d")!;
    ctx.scale(2, 2);
    panel.append(canvas);
    host.append(panel);
    const texture = new THREE.CanvasTexture(canvas);
    texture.colorSpace = THREE.SRGBColorSpace;
    texture.generateMipmaps = false;
    texture.minFilter = THREE.LinearFilter;
    const mesh = new THREE.Mesh(new THREE.PlaneGeometry(width / 2000, height / 2000),
        new THREE.MeshBasicMaterial({ map: texture, transparent: true, depthTest: false, depthWrite: false, toneMapped: false }));
    mesh.name = "IMM playback";
    mesh.renderOrder = 10000;
    mesh.visible = false;
    rig.add(mesh);
    let buttons: Button[] = [];
    let page = 0, hover = -1, previousState = "", lastProgress = -1;
    let disposed = false, hidden = false;
    let lastView: number | undefined;
    const images = new Map<number, ImageBitmap>();
    const overlays: HTMLButtonElement[] = [];
    const xr = renderer.xr;
    const ended = () => clock.durationTicks > 0 && clock.timeTicks >= clock.durationTicks;
    function toggle() {
        if (ended() && !clock.waiting) source.restart();
        else source.toggle();
    }
    function layout(inVR: boolean) {
        const list: Button[] = [];
        const chapter = clock.chapterIndex;
        const visible = viewpoints.slice(page * pageSize, (page + 1) * pageSize);
        const columns = visible.length === 4 ? 2 : 3;
        visible.forEach(({ id, name }, i) => {
            const title = name || `View ${page * pageSize + i + 1}`;
            const row = Math.floor(i / columns);
            const count = Math.min(columns, visible.length - row * columns);
            list.push({ x: (width - count * 123 + 3) / 2 + i % columns * 123, y: 10 + row * 105, w: 120, h: 99,
                title, label: title, view: id, action: () => source.selectViewpoint(id) });
        });
        if (pages > 1) {
            for (const step of [-1, 1]) list.push({
                x: step < 0 ? 12 : 294, y: rows * 105 + 9, w: 84, h: 40,
                title: step < 0 ? "Previous views" : "More views", label: step < 0 ? "‹" : "›",
                disabled: page + step < 0 || page + step >= pages, action: () => { page += step; },
            });
        }
        const play = clock.waiting ? "Continue" : ended() ? "Replay" : clock.playing ? "Pause" : "Play";
        const y = height - 66;
        if (inVR) list.push({ x: 12, y, w: 55, h: 53, label: "×", title: "Exit VR", action: () => void xr.getSession()?.end() });
        list.push(
            { x: inVR ? 73 : 12, y, w: inVR ? 54 : 115, h: 53, label: inVR ? "«" : "Rewind", title: "Rewind", action: source.restart },
            { x: 133, y, w: 54, h: 53, label: "‹", title: "Previous chapter", disabled: chapter <= 0,
                action: () => source.selectChapter(chapter - 1) },
            { x: 193, y, w: 125, h: 53, label: play, title: play, primary: true, action: toggle },
            { x: 324, y, w: 54, h: 53, label: "›", title: "Next chapter",
                disabled: chapter + 1 >= clock.document.chapters.length, action: () => source.selectChapter(chapter + 1) },
        );
        buttons = list;
        if (inVR) return;
        while (overlays.length > list.length) overlays.pop()?.remove();
        list.forEach((b, i) => {
            let el = overlays[i];
            if (!el) {
                el = document.createElement("button");
                el.type = "button";
                el.onclick = () => buttons[i]?.action();
                el.onpointerenter = el.onfocus = () => { hover = i; };
                el.onpointerleave = el.onblur = () => { hover = -1; };
                overlays.push(el);
                panel.append(el);
            }
            if (b.primary) el.id = clock.waiting ? "continue" : "play-pause";
            el.title = b.title;
            el.setAttribute("aria-label", b.title);
            if (b.view !== undefined) el.setAttribute("aria-pressed", String(b.view === source.activeViewpoint));
            el.disabled = !!b.disabled;
            el.style.cssText = `position:absolute;opacity:0;cursor:pointer;min-width:0;min-height:0;padding:0;left:${b.x / width * 100}%;top:${b.y / height * 100}%;width:${b.w / width * 100}%;height:${b.h / height * 100}%`;
        });
    }
    function box(x: number, y: number, w: number, h: number, color: string, radius = 8) {
        ctx.beginPath();
        ctx.roundRect(x, y, w, h, radius);
        ctx.fillStyle = color;
        ctx.fill();
    }
    function draw(inVR: boolean) {
        ctx.clearRect(0, 0, width, height);
        box(0, 0, width, height, "#131d29", 14);
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";
        ctx.font = "600 18px system-ui";
        ctx.fillStyle = "#e2ebf5";
        if (pages > 1) ctx.fillText(`${page + 1} / ${pages}`, width / 2, rows * 105 + 29);
        buttons.forEach((b, i) => {
            const { x, y, w, h } = b;
            const active = b.view !== undefined && b.view === source.activeViewpoint;
            const img = b.view === undefined ? undefined : images.get(b.view);
            ctx.save();
            if (b.disabled) ctx.globalAlpha = .38;
            box(x, y, w, h, b.primary ? "#74e0cb" : "#2b3c50");
            if (img) {
                ctx.clip();
                const scale = Math.max(w / img.width, h / img.height);
                const sw = w / scale, sh = h / scale;
                ctx.drawImage(img, (img.width - sw) / 2, (img.height - sh) / 2, sw, sh, x, y, w, h);
            } else {
                ctx.fillStyle = b.primary ? "#102331" : "#f0f5fa";
                ctx.font = b.label.length === 1 ? "32px system-ui" : "600 18px system-ui";
                ctx.fillText(b.label, x + w / 2, y + h / 2, w - 12);
            }
            ctx.restore();
            if (active || (i === hover && !b.disabled)) {
                ctx.lineWidth = 3;
                ctx.strokeStyle = i === hover ? "#fff" : "#74e0cb";
                ctx.stroke();
            }
        });
        lastProgress = -1;
        texture.needsUpdate = inVR;
    }
    const slider = document.createElement("input");
    slider.type = "range";
    slider.setAttribute("aria-label", "Playback position");
    slider.max = String(clock.durationTicks);
    slider.style.cssText = `position:absolute;opacity:0;left:3%;width:94%;top:${(height - 95) / height * 100}%;height:${28 / height * 100}%;margin:0;cursor:pointer`;
    slider.oninput = () => source.seek(slider.valueAsNumber / clock.document.ticksPerSecond);
    panel.append(slider);
    let lastHover = -1;
    function update(inVR: boolean) {
        if (source.activeViewpoint !== lastView) {
            lastView = source.activeViewpoint;
            const index = viewpoints.findIndex(v => v.id === lastView);
            if (index >= 0) page = Math.floor(index / pageSize);
        }
        const state = `${inVR}/${page}/${lastView}/${clock.chapterIndex}/${clock.waiting}/${clock.playing}/${ended()}`;
        const changed = state !== previousState;
        if (changed) {
            previousState = state;
            layout(inVR);
        }
        if (changed || lastHover !== hover) {
            lastHover = hover;
            draw(inVR);
        }
        const duration = Math.max(1, clock.durationTicks);
        const progress = Math.round(366 * clock.timeTicks / duration);
        if (lastProgress === progress) return;
        lastProgress = progress;
        if (!inVR) slider.value = String(clock.timeTicks);
        const y = height - 84;
        ctx.fillStyle = "#41526a";
        ctx.fillRect(12, y, 366, 7);
        ctx.fillStyle = "#74e0cb";
        ctx.fillRect(12, y, progress, 7);
        ctx.fillStyle = "#131d29";
        for (const chapter of clock.document.chapters) {
            if (chapter.startTicks > 0) ctx.fillRect(12 + 366 * chapter.startTicks / duration, y, 3, 7);
        }
        if (inVR) texture.needsUpdate = true;
    }
    const pose = new THREE.Matrix4(), inverse = new THREE.Matrix4();
    const point = new THREE.Vector3(), direction = new THREE.Vector3();
    const cursor = new THREE.Mesh(new THREE.CircleGeometry(.0028, 16),
        new THREE.MeshBasicMaterial({ color: 0xffffff, transparent: true, depthTest: false, depthWrite: false }));
    cursor.renderOrder = 10001;
    mesh.add(cursor);
    let pressed = 0, contact = true, neutral = false;
    function track(frame: XRFrame) {
        const space = xr.getReferenceSpace();
        const sources = Array.from(frame.session.inputSources);
        const left = sources.find(s => s.handedness === "left");
        const right = sources.find(s => s.handedness === "right");
        const down = (right?.gamepad?.buttons[0]?.pressed ? 1 : 0) |
            (right?.gamepad?.buttons[4]?.pressed ? 2 : 0) |
            (right?.gamepad?.buttons[5]?.pressed ? 4 : 0) |
            (left?.gamepad?.buttons[5]?.pressed ? 8 : 0);
        const edge = neutral ? down & ~pressed : 0;
        pressed = down;
        if (!down) neutral = true;
        if (edge & 2) toggle();
        if (edge & 4) void frame.session.end();
        if (edge & 8) hidden = !hidden;
        const mount = space && left ? frame.getPose(left.gripSpace ?? left.targetRaySpace, space) : null;
        mesh.visible = !!mount && !hidden;
        cursor.visible = false;
        hover = -1;
        if (!mount || !mesh.visible || !space) { contact = true; return; }
        mesh.matrix.fromArray(mount.transform.matrix);
        mesh.matrix.decompose(mesh.position, mesh.quaternion, mesh.scale);
        // WebXR points along -Z. Raise the lower edge above the support hand.
        mesh.translateY(.075 + height / 4000);
        mesh.translateZ(-.01);
        mesh.rotateX(-.18);
        mesh.updateMatrix();
        const aim = right && frame.getPose(right.targetRaySpace, space);
        if (!aim) { contact = true; return; }
        inverse.copy(mesh.matrix).invert();
        pose.fromArray(aim.transform.matrix).premultiply(inverse);
        point.setFromMatrixPosition(pose);
        direction.set(0, 0, -1).transformDirection(pose);
        const near = point.z >= -.012 && point.z <= .012;
        if (!near) {
            contact = false;
            if (direction.z >= -.001 || point.z < 0) return;
            point.addScaledVector(direction, -point.z / direction.z);
        }
        const x = point.x * 2000 + width / 2;
        const y = height / 2 - point.y * 2000;
        if (x < 0 || x > width || y < 0 || y > height) return;
        hover = buttons.findIndex(b => x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h);
        cursor.visible = true;
        cursor.position.set(point.x, point.y, .001);
        const button = buttons[hover];
        if (neutral && button && !button.disabled && ((edge & 1) || (near && !contact && !(down & 1)))) button.action();
        contact = near;
    }
    let desktopFrame = 0, xrFrame = 0;
    let session: XRSession | null = null;
    function tick(_time: number, frame?: XRFrame) {
        if (disposed) return;
        if (frame && session) {
            update(true);
            track(frame);
            xrFrame = session.requestAnimationFrame(tick);
        } else if (!session) {
            update(false);
            desktopFrame = requestAnimationFrame(tick);
        }
    }
    function switchMode() {
        cancelAnimationFrame(desktopFrame);
        session?.cancelAnimationFrame(xrFrame);
        session = xr.getSession();
        panel.hidden = !!session;
        mesh.visible = hidden = neutral = false;
        contact = true;
        hover = -1;
        if (session) xrFrame = session.requestAnimationFrame(tick);
        else tick(0);
    }
    xr.addEventListener("sessionstart", switchMode);
    xr.addEventListener("sessionend", switchMode);
    switchMode();
    void source.getViewpointThumbnails().then(tiles => Promise.all(tiles.map(async tile => {
        const image = await createImageBitmap(tile.blob).catch(() => null);
        if (!image) return;
        if (disposed) image.close();
        else { images.set(tile.layerId, image); previousState = ""; }
    }))).catch(error => console.warn("IMM viewpoint images unavailable", error));
    return () => {
        disposed = true;
        cancelAnimationFrame(desktopFrame);
        session?.cancelAnimationFrame(xrFrame);
        xr.removeEventListener("sessionstart", switchMode);
        xr.removeEventListener("sessionend", switchMode);
        panel.remove();
        mesh.removeFromParent();
        for (const item of [cursor, mesh]) { item.geometry.dispose(); item.material.dispose(); }
        texture.dispose();
        images.forEach(image => image.close());
    };
}

