import Clients from '@/components/shared/Clients'
import FinancialBlog from '@/components/shared/FinancialBlog'
import Services from '@/components/shared/Services'
import TeamMembers from '@/components/shared/TeamMembers'
import FooterV2 from '@/components/footer/FooterV2'
import AboutCrypto from '@/components/home-7/AboutCrypto'
import CryptoMarket from '@/components/home-7/CryptoMarket'
import Hero from '@/components/home-7/Hero'
import ProcessInstallation from '@/components/home-7/ProcessInstallation'
import TimeLine from '@/components/home-7/TimeLine'
import SecondaryNavbar from '@/components/navbar/SecondaryNavbar'

export const metadata = {
  title: 'decisao.net',
}

export default function Home() {
  return (
    <>
    <SecondaryNavbar hideTopBar />
      <main>
        <Hero />
        <AboutCrypto />
        <ProcessInstallation />
        <Services />
        <TeamMembers className="" />
        <TimeLine />
        <CryptoMarket />
        <FinancialBlog className="dark:bg-dark-300 pb-150" />
        <Clients sectionTitle={false} className={'pt-0 pb-0'} />
      </main>
      <FooterV2 />
    </>
  )
}
