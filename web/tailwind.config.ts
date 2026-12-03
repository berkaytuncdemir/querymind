import type { Config } from 'tailwindcss';

export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      fontFamily: {
        sans: ['Inter', 'ui-sans-serif', 'system-ui', 'sans-serif'],
        mono: ['"JetBrains Mono"', 'ui-monospace', 'SFMono-Regular', 'Menlo', 'monospace'],
      },
      colors: {
        surface: {
          950: '#07090d',
          900: '#0c1017',
          850: '#11161f',
          800: '#161c27',
          700: '#212a38',
          600: '#2d3848',
        },
      },
      keyframes: {
        'slide-in': { from: { transform: 'translateX(100%)' }, to: { transform: 'translateX(0)' } },
      },
      animation: {
        'slide-in': 'slide-in 180ms ease-out',
      },
    },
  },
  plugins: [],
} satisfies Config;
