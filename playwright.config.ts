import {defineConfig} from '@playwright/test'

export default defineConfig({
  testDir:'./tests', testMatch:'*.spec.ts', timeout:20000, expect:{timeout:4500},
  workers:3, reporter:'list', outputDir:'artifacts/playwright',
  use:{
    baseURL:'http://127.0.0.1:48759', channel:'chrome', viewport:{width:1340,height:825},
    screenshot:'only-on-failure', trace:'retain-on-failure'
  },
  webServer:{ command:'npm exec -- vite preview --host 127.0.0.1 --port 48759 --strictPort',
    url:'http://127.0.0.1:48759', reuseExistingServer:false, timeout:30000 }
})
