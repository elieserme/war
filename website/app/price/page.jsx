import FooterV2 from '@/components/footer/FooterV2'
import SecondaryNavbar from '@/components/navbar/SecondaryNavbar'
import PriceChoose from '@/components/price/PriceChoose'

import Counter from '@/components/shared/Counter'
import Faq from '@/components/shared/Faq'
import Pricing from '@/components/shared/Pricing'

export const metadata = {
  title: 'Planos',
}

const Price = () => {
  return (
    <>
      <SecondaryNavbar />
      <main>
        <section className="relative overflow-hidden bg-white pt-[120px]  dark:bg-dark-300 max-lg:pt-150 max-md:mb-25">
          <Pricing showPricingText={true} largeTitle pricingDescription />
        </section>
        <Counter />
        <PriceChoose />
        <Faq />
      </main>
      <FooterV2 />
    </>
  )
}

export default Price
