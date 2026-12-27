const path = require('path');

const JS_DIR = path.resolve(__dirname, '../../src/YoutubeAsciiBlazor/wwwroot/js');

const ALL_STUDIO_MODULES = [
    'asciiCore',
    'asciiGlyphAtlas',
    'asciiWebGLRenderer',
    'asciiCanvas2DRenderer',
    'asciiMonoRenderer',
    'asciiBrowserUtils',
    'asciiAudio',
    'asciiRenderer'
];

/**
 * Loads one or more browser IIFE modules in order into a fresh jsdom window state.
 * Uses jest.resetModules() so module-local state does not leak across tests while
 * preserving native Jest stack traces and code coverage instrumentation.
 */
function loadModules(moduleNames) {
    jest.resetModules();
    delete window.__asciiStudio;
    delete window.asciiRenderer;
    delete window.asciiAudio;

    for (const name of moduleNames) {
        const filename = name.endsWith('.js') ? name : `${name}.js`;
        require(path.join(JS_DIR, filename));
    }

    return {
        studio: window.__asciiStudio,
        asciiRenderer: window.asciiRenderer,
        asciiAudio: window.asciiAudio
    };
}

function loadAllModules() {
    return loadModules(ALL_STUDIO_MODULES);
}

/**
 * Creates a mocked HTMLCanvasElement 2D rendering context.
 */
function createMock2DContext(overrides = {}) {
    return {
        font: '',
        textBaseline: '',
        textAlign: '',
        fillStyle: '',
        imageSmoothingEnabled: true,
        measureText: jest.fn((text) => ({ width: text.length * 60 })),
        clearRect: jest.fn(),
        fillRect: jest.fn(),
        fillText: jest.fn(),
        save: jest.fn(),
        restore: jest.fn(),
        beginPath: jest.fn(),
        rect: jest.fn(),
        clip: jest.fn(),
        setTransform: jest.fn(),
        drawImage: jest.fn(),
        createImageData: jest.fn((w, h) => ({
            width: w,
            height: h,
            data: new Uint8ClampedArray(w * h * 4)
        })),
        putImageData: jest.fn(),
        ...overrides
    };
}

/**
 * Creates a mocked WebGL2RenderingContext covering all constants and calls
 * exercised by asciiWebGLRenderer.js.
 */
function createMockWebGL2Context(overrides = {}) {
    let nextId = 1;
    return {
        VERTEX_SHADER: 0x8B31,
        FRAGMENT_SHADER: 0x8B30,
        COMPILE_STATUS: 0x8B81,
        LINK_STATUS: 0x8B82,
        TEXTURE_2D: 0x0DE1,
        TEXTURE_WRAP_S: 0x2802,
        TEXTURE_WRAP_T: 0x2803,
        CLAMP_TO_EDGE: 0x812F,
        TEXTURE_MIN_FILTER: 0x2801,
        TEXTURE_MAG_FILTER: 0x2800,
        LINEAR: 0x2601,
        NEAREST: 0x2600,
        UNPACK_FLIP_Y_WEBGL: 0x9240,
        UNPACK_ALIGNMENT: 0x0CF5,
        TEXTURE0: 0x84C0,
        TEXTURE1: 0x84C1,
        TEXTURE2: 0x84C2,
        RGB8: 0x8051,
        RGB: 0x1907,
        RGBA8: 0x8058,
        RGBA: 0x1908,
        R8: 0x8229,
        RED: 0x1903,
        UNSIGNED_BYTE: 0x1401,
        BLEND: 0x0BE2,
        DEPTH_TEST: 0x0B71,
        CULL_FACE: 0x0B44,
        TRIANGLES: 0x0004,
        COLOR_BUFFER_BIT: 0x4000,

        isContextLost: jest.fn(() => false),
        createShader: jest.fn((type) => ({ __type: 'shader', type, id: nextId++ })),
        shaderSource: jest.fn(),
        compileShader: jest.fn(),
        getShaderParameter: jest.fn(() => true),
        getShaderInfoLog: jest.fn(() => ''),
        deleteShader: jest.fn(),
        createProgram: jest.fn(() => ({ __type: 'program', id: nextId++ })),
        attachShader: jest.fn(),
        linkProgram: jest.fn(),
        getProgramParameter: jest.fn(() => true),
        getProgramInfoLog: jest.fn(() => ''),
        deleteProgram: jest.fn(),
        createVertexArray: jest.fn(() => ({ __type: 'vao', id: nextId++ })),
        deleteVertexArray: jest.fn(),
        createTexture: jest.fn(() => ({ __type: 'texture', id: nextId++ })),
        deleteTexture: jest.fn(),
        bindTexture: jest.fn(),
        texParameteri: jest.fn(),
        pixelStorei: jest.fn(),
        activeTexture: jest.fn(),
        texImage2D: jest.fn(),
        texSubImage2D: jest.fn(),
        disable: jest.fn(),
        getUniformLocation: jest.fn((_program, name) => ({ __uniform: name })),
        useProgram: jest.fn(),
        bindVertexArray: jest.fn(),
        uniform1i: jest.fn(),
        uniform1f: jest.fn(),
        uniform2f: jest.fn(),
        uniform3f: jest.fn(),
        viewport: jest.fn(),
        drawArrays: jest.fn(),
        clearColor: jest.fn(),
        clear: jest.fn(),
        ...overrides
    };
}

/**
 * Configures getBoundingClientRect and optional padding styles on a DOM element.
 */
function mockElementBounds(element, { width = 960, height = 540, paddingLeft = 0, paddingRight = 0, paddingTop = 0, paddingBottom = 0 } = {}) {
    element.style.paddingLeft = `${paddingLeft}px`;
    element.style.paddingRight = `${paddingRight}px`;
    element.style.paddingTop = `${paddingTop}px`;
    element.style.paddingBottom = `${paddingBottom}px`;
    element.getBoundingClientRect = jest.fn(() => ({
        width,
        height,
        top: 0,
        left: 0,
        right: width,
        bottom: height,
        x: 0,
        y: 0,
        toJSON: () => ({})
    }));
    return element;
}

module.exports = {
    ALL_STUDIO_MODULES,
    loadModules,
    loadAllModules,
    createMock2DContext,
    createMockWebGL2Context,
    mockElementBounds
};
