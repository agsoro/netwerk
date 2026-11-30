/** @type {import('tailwindcss').Config} */
export default {
  darkMode: 'class',
  content: [
    './Pages/**/*.cshtml',
    './src/frontend/**/*.{ts,tsx}'
  ],
  theme: {
    extend: {
      fontFamily: {
        sans: ['Inter', 'ui-sans-serif', 'system-ui', '-apple-system', 'Segoe UI', 'sans-serif']
      }
    }
  },
  plugins: []
};
