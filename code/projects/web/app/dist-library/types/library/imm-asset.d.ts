import * as THREE from "three";
import type { ImmDocument, ImmTransform } from "../format/imm-document";
import { ImmThreeView } from "../render-three/imm-three-view";
import { ImmPlaybackController, type ImmPlaybackSnapshot } from "../runtime/imm-playback";
import type { StagedLoadWork } from "../staged-loading";
import { IMMLoadSession, type IMMLoadTelemetry } from "./imm-load-session";
export interface IMMViewpointThumbnail {
    layerId: number;
    name: string;
    blob: Blob;
}
export interface IMMViewpointPose {
    layerId: number;
    name: string;
    tracking: "eye" | "floor" | null;
    transform: ImmTransform;
    activationKey: string;
}
export interface IMMFrameResult {
    /** Borrowed evaluation state, valid until the next update(). */
    snapshot: ImmPlaybackSnapshot;
    authoredCamera?: IMMViewpointPose;
}
export interface IMMAssetOptions {
    renderer: THREE.WebGLRenderer;
    audio?: boolean;
    audioContext?: AudioContext;
    onBackgroundError?: (error: unknown) => void;
}
export declare class IMMAsset {
    #private;
    readonly scene: THREE.Group;
    readonly document: ImmDocument;
    readonly playback: ImmPlaybackController;
    readonly view: ImmThreeView;
    readonly backgroundComplete: Promise<void>;
    readonly loadTelemetry: IMMLoadTelemetry;
    get activeViewpoint(): number | undefined;
    constructor(document: ImmDocument, session: IMMLoadSession, remainingWork: readonly StagedLoadWork[], loadTelemetry: IMMLoadTelemetry, options: IMMAssetOptions);
    get playing(): boolean;
    get waiting(): boolean;
    get timeSeconds(): number;
    get durationSeconds(): number;
    get chapters(): import("../format/imm-document").ImmChapter[];
    get viewpoints(): import("../format/imm-document").ImmLayer[];
    /** Authored screenshots in viewpoint order, independent of playback and camera selection. */
    getViewpointThumbnails(): Promise<IMMViewpointThumbnail[]>;
    play(): void;
    pause(): void;
    continue(): void;
    restart(): IMMViewpointPose | undefined;
    seek(seconds: number): IMMViewpointPose | undefined;
    selectChapter(index: number): IMMViewpointPose | undefined;
    selectViewpoint(layerId: number): IMMViewpointPose;
    initialAuthoredCamera(): IMMViewpointPose | undefined;
    /** Evaluate and render using reusable state. Consume the snapshot before the next update(). */
    update(animationTimeMs: number, camera: THREE.Camera): IMMFrameResult;
    setMuted(muted: boolean): void;
    enableAudio(): Promise<void>;
    dispose(): Promise<void>;
}
export declare function viewpointThumbnails(viewpoints: ImmDocument["layers"]): Promise<IMMViewpointThumbnail[]>;
export declare function desktopIMMViewpoint(pose: IMMViewpointPose): IMMViewpointPose;
//# sourceMappingURL=imm-asset.d.ts.map