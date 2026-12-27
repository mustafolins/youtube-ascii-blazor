/** @type {import('jest').Config} */
module.exports = {
    testEnvironment: 'jsdom',
    roots: ['<rootDir>/tests/js'],
    testMatch: ['**/*.test.js'],
    clearMocks: true,
    restoreMocks: true,
    collectCoverageFrom: [
        'src/YoutubeAsciiBlazor/wwwroot/js/**/*.js'
    ]
};
