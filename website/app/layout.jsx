import ThemeSwitcher from '@/components/theme/ThemeSwitcher'
import '@/styles/theme.css'
import { cn } from '@/utils/cn'
import { ThemeModeProvider } from '@/utils/ThemeModeProvider'
import { Inter, Playfair_Display, Plus_Jakarta_Sans } from 'next/font/google'
import PropTypes from 'prop-types'

const inter = Inter({
  weight: ['200', '300', '400', '500', '600', '700', '800'],
  style: ['normal'],
  subsets: ['latin'],
  display: 'swap',
  variable: '--font-inter',
})
const jakarta_sans = Plus_Jakarta_Sans({
  weight: ['200', '300', '400', '500', '600', '700', '800'],
  style: ['normal'],
  subsets: ['latin'],
  display: 'swap',
  variable: '--font-jakarta',
})
const playfair = Playfair_Display({
  weight: ['600'],
  style: ['normal'],
  subsets: ['latin'],
  display: 'swap',
  variable: '--font-playfair',
})

export const metadata = {
  title: {
    default: 'decisao.net',
    template: 'decisao.net • %s',
  },
  description:
    'decisao.net é um site de decisões inteligentes para empresas mais eficientes',
}

export default function RootLayout({ children }) {
  return (
    <html lang="pt-br">
      <body
        className={cn(
          'dark:bg-dark-300 relative overflow-x-hidden bg-white text-base antialiased',
          inter.variable,
          jakarta_sans.variable,
          playfair.variable,
        )}>
        <ThemeModeProvider>
          <ThemeSwitcher />
          {children}
        </ThemeModeProvider>
      </body>
    </html>
  )
}

RootLayout.propTypes = {
  children: PropTypes.node,
}
