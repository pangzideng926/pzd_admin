import { setupFixtures } from './helpers/fixtures.mjs';

const fx = await setupFixtures();
console.log(`fixtures 就绪：${Object.keys(fx).filter((k) => k !== 'createdAt').length} 项（幂等，已存在则复用）`);
