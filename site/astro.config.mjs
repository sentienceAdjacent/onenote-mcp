// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

// Static pages only. The Worker in ../worker serves site/dist and answers /api/*.
export default defineConfig({
  site: 'https://onenote-com-mcp.sentienceadjacent.com',
  output: 'static',
  integrations: [
    starlight({
      title: 'OneNote MCP',
      social: [
        { icon: 'github', label: 'GitHub', href: 'https://github.com/sentienceAdjacent/onenote-mcp' },
      ],
      components: { Banner: './src/components/Banner.astro' },
      // The design's page order (docs/superpowers/specs/2026-12-04-docs-site-design.md, "Pages").
      sidebar: [
        { label: 'Home', link: '/' },
        {
          label: 'Install',
          items: [
            { label: 'Claude desktop app', slug: 'install/desktop-app' },
            { label: 'Claude Code', slug: 'install/claude-code' },
            { label: 'For developers', slug: 'install/for-developers' },
          ],
        },
        { label: 'Use it', slug: 'use-it' },
        { label: 'Permissions', slug: 'permissions' },
        { label: 'Undo and recovery', slug: 'undo-and-recovery' },
        { label: 'Features and limits', slug: 'features-and-limits' },
        { label: 'Troubleshooting', slug: 'troubleshooting' },
        { label: 'Your notes and privacy', slug: 'privacy' },
        { label: 'For agents', slug: 'for-agents' },
        { label: 'Open bugs', slug: 'bugs' },
        { label: 'Backlog', slug: 'backlog' },
        { label: 'Report a bug or request a feature', slug: 'send-a-report' },
        { label: 'Support the project', slug: 'support' },
      ],
    }),
  ],
});
