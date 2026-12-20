import * as THREE from "three";
import type { ImmPlaybackController } from "../runtime/imm-playback";
import type { IMMAsset, IMMViewpointPose, IMMViewpointThumbnail } from "./imm-asset";
export interface IMMControlSource {
    playback: ImmPlaybackController;
    viewpoints: {
        id: number;
        name: string;
    }[];
    readonly activeViewpoint: number | undefined;
    getViewpointThumbnails(): Promise<IMMViewpointThumbnail[]>;
    toggle(): void;
    restart(): void;
    selectChapter(index: number): void;
    selectViewpoint(id: number): void;
    seek(seconds: number): void;
}
export declare function assetControls(asset: IMMAsset, apply: (pose?: IMMViewpointPose) => void): IMMControlSource;
/** One layout in CSS pixels on desktop and half millimetres in tracking space. */
export declare function mountIMMControls(source: IMMControlSource, renderer: THREE.WebGLRenderer, rig: THREE.Object3D, host: HTMLElement): () => void;
//# sourceMappingURL=imm-controls.d.ts.map