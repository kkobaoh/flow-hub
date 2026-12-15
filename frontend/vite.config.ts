import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig(({ mode }) => {
  /** 開発用のサーバーから、つなぎに行く FlowHub.Api の場所。環境変数 FLOWHUB_API_URL で変えられる（E2E では、テストが起こした Api を指す）。 */
  const api = loadEnv(mode, '.', 'FLOWHUB_').FLOWHUB_API_URL ?? 'http://localhost:5020';
  return {
    plugins: [react(), tailwindcss()],
    build: {
      rolldownOptions: {
        output: {
          // ライブラリ（React、SignalR など）を、画面のコードとは別のかたまりにする。はじめに読む1つのかたまりを小さく保ち
          // （Vite の「500KB を超えた」警告を出さない）、画面だけを直したときにライブラリの分を読み直さずに済ませる
          codeSplitting: { groups: [{ name: 'vendor', test: /node_modules/ }] },
        },
      },
    },
    server: {
      // 画面とサーバーの通信（SignalR のハブと HTTP の窓口）は、開発用のサーバーを通して Api へ渡す
      proxy: {
        '/identity/': { target: api },
        '/hubs': { target: api, agent: false },
        '/system': { target: api },
        '/transports': { target: api },
        '/agvs': { target: api },
        '/agv-types': { target: api },
        '/agv-registrations': { target: api },
        '/configuration': { target: api },
        // 画面の道（# より前）は / だけなので、/map/ で始まる道は Api へ渡してよい
        '/map/': { target: api },
        '/devices': { target: api },
        '/consumables': { target: api },
        '/works': { target: api },
        '/messages': { target: api },
      },
    },
  };
});
